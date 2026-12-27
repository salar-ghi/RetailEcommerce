using System.Diagnostics;
using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain;
using Domain.Entities;
using Domain.Enums;
using Domain.IRepositories;
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Diagnostics;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Presentation.Controllers;
using Presentation.Helpers;
using Presentation.Middleware;
using Presentation.Services;
using SkiaSharp;
using Xunit;

namespace UnitTests;

public class HomePerformanceAndPipelineUpgradeTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _webRootDir;

    private sealed class SqliteTestAppDbContext : AppDbContext
    {
        public SqliteTestAppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    var colType = property.GetColumnType();
                    if (!string.IsNullOrEmpty(colType) && colType.Contains("max", StringComparison.OrdinalIgnoreCase))
                    {
                        property.SetColumnType(property.ClrType == typeof(byte[]) ? "BLOB" : "TEXT");
                    }

                    if (property.IsConcurrencyToken && property.ClrType == typeof(byte[]))
                    {
                        property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
                        property.SetDefaultValueSql("X'01'");
                    }
                }
            }
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset initialUtcNow) => _utcNow = initialUtcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    public HomePerformanceAndPipelineUpgradeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"home-upgrade-{Guid.NewGuid():N}");
        _webRootDir = Path.Combine(_tempDir, "wwwroot");
        Directory.CreateDirectory(_webRootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup errors
            }
        }
    }

    [Fact]
    public async Task HomeCacheService_Singleflight_PreventsStampede_AndComputesETagOnce()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisStore = new Dictionary<string, HomeCacheEnvelope>();
        var redisReads = 0;
        var redisWrites = 0;

        var redisMock = new Mock<IRedisCacheService>();
        redisMock.Setup(r => r.GetCachedDataAsync<HomeCacheEnvelope>(It.IsAny<string>()))
            .ReturnsAsync((string key) =>
            {
                Interlocked.Increment(ref redisReads);
                return redisStore.TryGetValue(key, out var val) ? val : null!;
            });
        redisMock.Setup(r => r.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<HomeCacheEnvelope>(), It.IsAny<TimeSpan>()))
            .Callback<string, HomeCacheEnvelope, TimeSpan>((key, val, _) =>
            {
                Interlocked.Increment(ref redisWrites);
                redisStore[key] = val;
            })
            .Returns(Task.CompletedTask);

        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero));
        using var cacheService = new HomeCacheService(memoryCache, redisMock.Object, scopeFactory: null, timeProvider);

        var factoryCalls = 0;
        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tasks = Enumerable.Range(0, 20).Select(_ =>
            cacheService.GetOrCreateEnvelopeAsync("desktop", async ct =>
            {
                Interlocked.Increment(ref factoryCalls);
                await startGate.Task.WaitAsync(ct);
                return CreateSampleHomeDto("stampede-check");
            })).ToArray();

        // Give all 20 callers a moment to queue on the singleflight semaphore
        await Task.Delay(30);
        startGate.SetResult();

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, factoryCalls);
        Assert.Equal(1, redisReads);
        Assert.Equal(1, redisWrites);

        var firstETag = results[0].ETag;
        Assert.False(string.IsNullOrWhiteSpace(firstETag));
        Assert.Equal(timeProvider.GetUtcNow(), results[0].RefreshedAtUtc);
        Assert.All(results, r =>
        {
            Assert.Equal(firstETag, r.ETag);
            Assert.Same(results[0], r);
        });

        redisMock.Verify(
            r => r.SetCachedDataAsync(HomeCacheService.DesktopCacheKey, It.IsAny<HomeCacheEnvelope>(), TimeSpan.FromMinutes(15)),
            Times.Once);
    }

    [Fact]
    public async Task HomeCacheService_Swr_ReturnsStaleImmediately_AndTriggersSingleBackgroundRefresh()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero));

        var buildCount = 0;
        var bgStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bgRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var homeServiceMock = new Mock<IHomeService>();
        homeServiceMock
            .Setup(s => s.BuildHomeIndexAsync("desktop", It.IsAny<CancellationToken>()))
            .Returns(async (string _, CancellationToken ct) =>
            {
                var n = Interlocked.Increment(ref buildCount);
                if (n == 1)
                {
                    return CreateSampleHomeDto("v1");
                }

                bgStarted.TrySetResult();
                await bgRelease.Task.WaitAsync(ct);
                return CreateSampleHomeDto("v2");
            });

        var services = new ServiceCollection();
        services.AddScoped(_ => homeServiceMock.Object);
        using var sp = services.BuildServiceProvider();

        using var cacheService = new HomeCacheService(
            memoryCache,
            redisCache: null,
            scopeFactory: sp.GetRequiredService<IServiceScopeFactory>(),
            timeProvider: timeProvider);

        // 1. Initial warm load at t=0
        var v1 = await cacheService.GetOrCreateEnvelopeAsync("desktop", ct => homeServiceMock.Object.BuildHomeIndexAsync("desktop", ct));
        Assert.Equal("v1", v1.Payload.HeroBanners[0].Title);
        Assert.Equal(1, buildCount);

        // 2. Advance past 2-minute soft fresh window (still inside 5-minute L1 TTL)
        timeProvider.Advance(TimeSpan.FromMinutes(2).Add(TimeSpan.FromSeconds(5)));

        // 3. Fire 5 concurrent requests -> ALL return v1 immediately without waiting for bgRelease!
        var staleReads = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            cacheService.GetOrCreateEnvelopeAsync("desktop", ct => homeServiceMock.Object.BuildHomeIndexAsync("desktop", ct))));

        Assert.All(staleReads, env => Assert.Equal(v1.ETag, env.ETag));

        await bgStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, buildCount); // Single background refresh only!

        // 4. Release background refresh -> subsequent hit returns v2 immediately
        bgRelease.SetResult();
        HomeCacheEnvelope? refreshed = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            refreshed = await cacheService.GetEnvelopeAsync("desktop");
            if (refreshed != null && refreshed.ETag != v1.ETag)
            {
                break;
            }
            await Task.Delay(10);
        }

        Assert.NotNull(refreshed);
        Assert.Equal("v2", refreshed!.Payload.HeroBanners[0].Title);
        Assert.NotEqual(v1.ETag, refreshed.ETag);
    }

    [Fact]
    public async Task HomeCacheService_InvalidateAndInvalidateAsync_ClearL1AndL2ForAllVariants_AndDebouncePreWarm()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisStore = new Dictionary<string, HomeCacheEnvelope>
        {
            [HomeCacheService.DesktopCacheKey] = new(CreateSampleHomeDto("d"), "\"d\"", DateTimeOffset.UtcNow),
            [HomeCacheService.MobileCacheKey] = new(CreateSampleHomeDto("m"), "\"m\"", DateTimeOffset.UtcNow),
            [HomeCacheService.DefaultCacheKey] = new(CreateSampleHomeDto("def"), "\"def\"", DateTimeOffset.UtcNow)
        };

        var redisMock = new Mock<IRedisCacheService>();
        redisMock.Setup(r => r.GetCachedDataAsync<HomeCacheEnvelope>(It.IsAny<string>()))
            .ReturnsAsync((string key) => redisStore.TryGetValue(key, out var val) ? val : null!);
        redisMock.Setup(r => r.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<HomeCacheEnvelope>(), It.IsAny<TimeSpan>()))
            .Callback<string, HomeCacheEnvelope, TimeSpan>((key, val, _) => redisStore[key] = val)
            .Returns(Task.CompletedTask);
        redisMock.Setup(r => r.RemoveCachedDataAsync(It.IsAny<string>()))
            .Callback<string>(key => redisStore.Remove(key))
            .Returns(Task.CompletedTask);

        var desktopBuilds = 0;
        var mobileBuilds = 0;
        var warmedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var homeServiceMock = new Mock<IHomeService>();
        homeServiceMock
            .Setup(s => s.BuildHomeIndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string dev, CancellationToken _) =>
            {
                if (dev == "desktop") Interlocked.Increment(ref desktopBuilds);
                if (dev == "mobile") Interlocked.Increment(ref mobileBuilds);
                if (Volatile.Read(ref desktopBuilds) >= 1 && Volatile.Read(ref mobileBuilds) >= 1)
                {
                    warmedSignal.TrySetResult();
                }
                return CreateSampleHomeDto($"warmed-{dev}");
            });

        var services = new ServiceCollection();
        services.AddScoped(_ => homeServiceMock.Object);
        using var sp = services.BuildServiceProvider();

        using var cacheService = new HomeCacheService(
            memoryCache,
            redisMock.Object,
            sp.GetRequiredService<IServiceScopeFactory>(),
            preWarmDebounceDelay: TimeSpan.FromMilliseconds(80));

        // Seed L1 memory directly including DefaultCacheKey
        memoryCache.Set(HomeCacheService.DesktopCacheKey, redisStore[HomeCacheService.DesktopCacheKey]);
        memoryCache.Set(HomeCacheService.MobileCacheKey, redisStore[HomeCacheService.MobileCacheKey]);
        memoryCache.Set(HomeCacheService.DefaultCacheKey, redisStore[HomeCacheService.DefaultCacheKey]);

        // Rapid burst of 3 invalidations (2 sync + 1 async) -> clears all 3 keys in L1 + L2 immediately, debounces pre-warm to 1 run
        cacheService.Invalidate();
        cacheService.Invalidate();
        await cacheService.InvalidateAsync();

        Assert.False(memoryCache.TryGetValue(HomeCacheService.DesktopCacheKey, out _));
        Assert.False(memoryCache.TryGetValue(HomeCacheService.MobileCacheKey, out _));
        Assert.False(memoryCache.TryGetValue(HomeCacheService.DefaultCacheKey, out _));
        Assert.Empty(redisStore);

        await warmedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(40); // Let both writes finish

        Assert.Equal(1, desktopBuilds);
        Assert.Equal(1, mobileBuilds);
        Assert.True(memoryCache.TryGetValue<HomeCacheEnvelope>(HomeCacheService.DesktopCacheKey, out _));
        Assert.True(memoryCache.TryGetValue<HomeCacheEnvelope>(HomeCacheService.MobileCacheKey, out _));
        Assert.True(redisStore.ContainsKey(HomeCacheService.DesktopCacheKey));
        Assert.True(redisStore.ContainsKey(HomeCacheService.MobileCacheKey));
    }

    [Fact]
    public async Task HomeCacheWarmupService_WarmsDesktopAndMobileNonBlocking_AndSurvivesDbFailure()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warmedDesktop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warmedMobile = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var homeServiceMock = new Mock<IHomeService>();
        homeServiceMock
            .Setup(s => s.BuildHomeIndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string dev, CancellationToken ct) =>
            {
                await gate.Task.WaitAsync(ct);
                if (dev == "desktop") warmedDesktop.TrySetResult();
                if (dev == "mobile") warmedMobile.TrySetResult();
                return CreateSampleHomeDto($"startup-{dev}");
            });

        var services = new ServiceCollection();
        services.AddScoped(_ => homeServiceMock.Object);
        using var sp = services.BuildServiceProvider();

        using var cacheService = new HomeCacheService(memoryCache, redisCache: null, sp.GetRequiredService<IServiceScopeFactory>());
        using var warmup = new HomeCacheWarmupService(cacheService, NullLogger<HomeCacheWarmupService>.Instance);

        // StartAsync returns immediately without waiting for DB gate
        var sw = Stopwatch.StartNew();
        await warmup.StartAsync(CancellationToken.None);
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 250, $"StartAsync should be non-blocking, took {sw.ElapsedMilliseconds}ms");

        gate.SetResult();
        await Task.WhenAll(warmedDesktop.Task, warmedMobile.Task).WaitAsync(TimeSpan.FromSeconds(5));
        await warmup.StopAsync(CancellationToken.None);

        Assert.NotNull(await cacheService.GetEnvelopeAsync("desktop"));
        Assert.NotNull(await cacheService.GetEnvelopeAsync("mobile"));

        // Verify startup warmup never throws when DB fails
        var failingHomeMock = new Mock<IHomeService>();
        failingHomeMock
            .Setup(s => s.BuildHomeIndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SQL timeout"));

        var failServices = new ServiceCollection();
        failServices.AddScoped(_ => failingHomeMock.Object);
        using var failSp = failServices.BuildServiceProvider();
        using var failCache = new HomeCacheService(memoryCache, redisCache: null, failSp.GetRequiredService<IServiceScopeFactory>());
        using var failWarmup = new HomeCacheWarmupService(failCache, NullLogger<HomeCacheWarmupService>.Instance);

        await failWarmup.StartAsync(CancellationToken.None);
        await Task.Delay(50);
        await failWarmup.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HomeService_ExecutesReadsInParallelScopes_AndHandles500Products_12Banners_Categories_Fallbacks_AndDiagnosticsZeroSql()
    {
        var dbName = $"homeperf_{Guid.NewGuid():N}";
        var connectionString = $"Data Source=file:{dbName}?mode=memory&cache=shared";
        using var keeperConnection = new SqliteConnection(connectionString);
        await keeperConnection.OpenAsync();

        var telemetryStore = new DbTelemetryStore();
        var httpAccessor = new HttpContextAccessor();
        var telemetryInterceptor = new DbTelemetryInterceptor(telemetryStore, httpAccessor);

        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(e => e.ContentRootPath).Returns(_tempDir);
        envMock.Setup(e => e.WebRootPath).Returns(_webRootDir);
        var imageHelper = new ImageHelper(envMock.Object);

        // Create real product & category source images on disk (without pre-generated _thumb.webp to test auto-generation)
        Directory.CreateDirectory(Path.Combine(_webRootDir, "images", "products"));
        Directory.CreateDirectory(Path.Combine(_webRootDir, "images", "categories"));
        var sampleWebp = CreateValidWebpBytes(800, 600);
        await File.WriteAllBytesAsync(Path.Combine(_webRootDir, "images", "products", "sample-card.webp"), sampleWebp);
        await File.WriteAllBytesAsync(Path.Combine(_webRootDir, "images", "categories", "cat-icon.webp"), sampleWebp);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMemoryCache();
        services.AddDistributedMemoryCache();
        services.AddSingleton<IHttpContextAccessor>(httpAccessor);
        services.AddSingleton(telemetryStore);
        services.AddSingleton(telemetryInterceptor);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddScoped<ICurrentUserService>(_ => new Mock<ICurrentUserService>().Object);
        services.AddSingleton<IWebHostEnvironment>(envMock.Object);
        services.AddScoped<IImageHelper, ImageHelper>();

        var typeAdapterConfig = new TypeAdapterConfig();
        typeAdapterConfig.Scan(typeof(ProductMappingProfile).Assembly);
        services.AddSingleton(typeAdapterConfig);
        services.AddScoped<IMapper, ServiceMapper>();

        services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite(connectionString)
                .AddInterceptors(telemetryInterceptor)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IBannerService, BannerService>();
        services.AddScoped<IProductService, ProductService>();
        services.AddScoped<CategoryService>();
        services.AddScoped<CategoryAttributeService>();
        services.AddScoped<IHomeService, HomeService>();
        services.AddSingleton<RedisCacheService>();
        services.AddSingleton<IRedisCacheService>(sp => sp.GetRequiredService<RedisCacheService>());
        services.AddSingleton<IHomeCacheService, HomeCacheService>();

        using var provider = services.BuildServiceProvider();

        // Seed 520 products across priority + non-hardcoded categories + 12 banners
        await using (var seedScope = provider.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            // Recreate SQLite-compatible schema using SqliteTestAppDbContext
            var sqliteOpts = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connectionString)
                .Options;
            await using var schemaDb = new SqliteTestAppDbContext(sqliteOpts);
            await schemaDb.Database.EnsureCreatedAsync();

            var brand = new Brand { Id = 1, Name = "BazarBrand", Description = "Desc" };
            schemaDb.Brands.Add(brand);

            var catDigital = new Category { Id = 1, Name = "کالای دیجیتال", Description = "Digital", ImageUrl = "images/categories/cat-icon.webp" };
            var catMobile = new Category { Id = 2, Name = "موبایل", Description = "Mobile", ParentId = 1, ImageUrl = "images/categories/cat-icon.webp" };
            var catPerfume = new Category { Id = 3, Name = "عطر و ادکلن", Description = "Perfume", ImageUrl = "images/categories/cat-icon.webp" };
            var catHome = new Category { Id = 4, Name = "لوازم خانگی", Description = "Appliances", ImageUrl = "images/categories/cat-icon.webp" };
            schemaDb.Categories.AddRange(catDigital, catMobile, catPerfume, catHome);

            var topPlacement = new BannerPlacement { Id = 1, Name = "HOME TOP", Code = BannerPageCode.HOME_TOP };
            var bottomPlacement = new BannerPlacement { Id = 2, Name = "HOME BOTTOM", Code = BannerPageCode.HOME_BOTTOM };
            schemaDb.BannerPlacement.AddRange(topPlacement, bottomPlacement);

            // 12 banners: 10 desktop+mobile, 1 desktop-only (should appear on mobile via fallback!), 1 mobile-only (should appear on desktop via fallback!), 1 empty (should be skipped!)
            for (var i = 1; i <= 10; i++)
            {
                var placementId = i <= 7 ? 1 : 2;
                schemaDb.Banners.Add(new Banner
                {
                    Id = i,
                    Name = $"Banner {i}",
                    ImageUrl = $"images/banners/d_{i}.webp",
                    MobileImageUrl = $"images/banners/m_{i}.webp",
                    Link = $"/b/{i}",
                    IsActive = true,
                    Priority = 100 - i,
                    BannerPlacementMaps = new List<BannerPlacementMap> { new() { BannerId = i, PlacementId = placementId } }
                });
            }
            schemaDb.Banners.Add(new Banner
            {
                Id = 11,
                Name = "DesktopOnlyFallback",
                ImageUrl = "images/banners/desktop_only.webp",
                MobileImageUrl = null,
                IsActive = true,
                Priority = 5,
                BannerPlacementMaps = new List<BannerPlacementMap> { new() { BannerId = 11, PlacementId = 1 } }
            });
            schemaDb.Banners.Add(new Banner
            {
                Id = 12,
                Name = "MobileOnlyFallback",
                ImageUrl = string.Empty,
                MobileImageUrl = "images/banners/mobile_only.webp",
                IsActive = true,
                Priority = 4,
                BannerPlacementMaps = new List<BannerPlacementMap> { new() { BannerId = 12, PlacementId = 2 } }
            });
            schemaDb.Banners.Add(new Banner
            {
                Id = 13,
                Name = "BothEmptySkipped",
                ImageUrl = string.Empty,
                MobileImageUrl = null,
                IsActive = true,
                Priority = 1,
                BannerPlacementMaps = new List<BannerPlacementMap> { new() { BannerId = 13, PlacementId = 1 } }
            });

            var now = DateTime.UtcNow;
            var products = new List<Product>(520);
            for (var i = 1; i <= 520; i++)
            {
                var catId = i switch
                {
                    <= 180 => 1,
                    <= 360 => 2,
                    <= 500 => 3,
                    _ => 4 // Newest products in non-hardcoded category "لوازم خانگی"
                };

                var hasDiscount = i % 10 == 0;
                products.Add(new Product
                {
                    Id = i,
                    Name = $"Product {i}",
                    Description = $"Description {i}",
                    CategoryId = catId,
                    BrandId = 1,
                    IsActive = true,
                    Status = ProductStatus.Active,
                    Availability = ProductAvailability.Available,
                    PricingStrategy = ProductPricingCalculator.StrategyFifo,
                    CreatedTime = now.AddMinutes(i),
                    StorageLocationNote = string.Empty,
                    Images = new List<ProductImage>
                    {
                        new() { ImageUrl = "images/products/sample-card.webp", IsPrimary = true }
                    },
                    Batches = new List<ProductInventoryBatch>
                    {
                        new()
                        {
                            BatchNumber = $"B-{i}",
                            CostPrice = hasDiscount ? 200_000m : 100_000m,
                            SellingPrice = hasDiscount ? 140_000m : 100_000m,
                            Currency = "IRR",
                            PricingTier = "retail",
                            EffectiveDate = now,
                            Quantity = 10,
                            Notes = string.Empty
                        }
                    }
                });
            }

            schemaDb.Products.AddRange(products);
            await schemaDb.SaveChangesAsync();
        }

        var homeCache = provider.GetRequiredService<IHomeCacheService>();
        var homeService = provider.GetRequiredService<IHomeService>();
        var homeController = new HomeController(homeService, homeCache);

        // Cold desktop + mobile requests
        var desktopCtx = new DefaultHttpContext();
        desktopCtx.Response.Body = new MemoryStream();
        homeController.ControllerContext = new ControllerContext { HttpContext = desktopCtx };
        Assert.IsType<EmptyResult>(await homeController.Index("desktop"));
        Assert.Equal(StatusCodes.Status200OK, desktopCtx.Response.StatusCode);
        desktopCtx.Response.Body.Position = 0;
        var desktopModel = (await System.Text.Json.JsonSerializer.DeserializeAsync<HomeIndexDto>(
            desktopCtx.Response.Body, ETagHelper.SerializerOptions))!;
        var desktopETag = homeController.Response.Headers.ETag.ToString();

        var mobileCtx = new DefaultHttpContext();
        mobileCtx.Response.Body = new MemoryStream();
        homeController.ControllerContext = new ControllerContext { HttpContext = mobileCtx };
        Assert.IsType<EmptyResult>(await homeController.Index("mobile"));
        Assert.Equal(StatusCodes.Status200OK, mobileCtx.Response.StatusCode);
        mobileCtx.Response.Body.Position = 0;
        var mobileModel = (await System.Text.Json.JsonSerializer.DeserializeAsync<HomeIndexDto>(
            mobileCtx.Response.Body, ETagHelper.SerializerOptions))!;
        var mobileETag = homeController.Response.Headers.ETag.ToString();

        // Verify 5 sections * 10 products = 50 products total
        Assert.Equal(5, desktopModel.ProductCarousels.Count);
        Assert.Equal(50, desktopModel.ProductCarousels.Sum(c => c.Products.Count));
        Assert.Equal("/offers", desktopModel.ProductCarousels.Single(c => c.Variant == "special").ViewAllLink);
        Assert.Equal("جدیدترین محصولات", desktopModel.ProductCarousels[^1].Title);
        Assert.Contains(desktopModel.ProductCarousels[^1].Products, p => p.CategoryId == 4); // Non-hardcoded category appears in newest!

        // Verify 400px _thumb.webp was generated and returned in ProductCardDto.ThumbnailUrl
        Assert.True(File.Exists(Path.Combine(_webRootDir, "images", "products", "sample-card_thumb.webp")));
        Assert.All(desktopModel.ProductCarousels.SelectMany(c => c.Products), p =>
        {
            Assert.Equal("images/products/sample-card_thumb.webp", p.ThumbnailUrl);
            Assert.Null(p.ContentBlocks);
        });

        // Verify 12 active banners (8 HeroBanners + 4 PromoBanners; empty banner 13 skipped)
        Assert.Equal(8, desktopModel.HeroBanners.Count);
        Assert.Equal(4, desktopModel.PromoBanners.Count);
        Assert.Equal(8, mobileModel.HeroBanners.Count);
        Assert.Equal(4, mobileModel.PromoBanners.Count);

        // Verify banner fallback behavior
        var desktopFallbackBanner = desktopModel.PromoBanners.Single(b => b.Id == 12);
        Assert.Equal("images/banners/mobile_only.webp", desktopFallbackBanner.ImageUrl);
        var mobileFallbackBanner = mobileModel.HeroBanners.Single(b => b.Id == 11);
        Assert.Equal("images/banners/desktop_only.webp", mobileFallbackBanner.ImageUrl);

        // Verify active top-level Categories populated with product counts including descendants
        Assert.Equal(3, desktopModel.Categories.Count); // 3 top-level roots: Digital (360), Perfume (140), Home (20)
        var digitalCategory = desktopModel.Categories.Single(c => c.Id == 1);
        Assert.Equal(360, digitalCategory.ProductCount);
        Assert.False(string.IsNullOrWhiteSpace(digitalCategory.Slug));
        Assert.Equal("images/categories/cat-icon.webp", digitalCategory.Image);

        // Reset telemetry and verify repeated warm GET /api/Home/Index (200 & 304) executes 0 SQL queries via DiagnosticsController
        using var diagScope = provider.CreateScope();
        var diagController = new DiagnosticsController(
            diagScope.ServiceProvider.GetRequiredService<AppDbContext>(),
            telemetryStore,
            diagScope.ServiceProvider.GetRequiredService<IDistributedCache>(),
            diagScope.ServiceProvider.GetRequiredService<IConfiguration>(),
            diagScope.ServiceProvider.GetRequiredService<IRedisCacheService>());

        diagController.ResetDbMetrics();

        var timingMiddleware = new DbServerTimingMiddleware(
            async ctx =>
            {
                var ctrl = new HomeController(homeService, homeCache)
                {
                    ControllerContext = new ControllerContext { HttpContext = ctx }
                };
                var device = ctx.Request.Query["device"].ToString();
                var res = await ctrl.Index(device);
                ctx.Response.StatusCode = res is StatusCodeResult scr ? scr.StatusCode : StatusCodes.Status200OK;
            },
            NullLogger<DbServerTimingMiddleware>.Instance,
            telemetryStore);

        for (var i = 0; i < 5; i++)
        {
            var ctxDesktop = new DefaultHttpContext();
            ctxDesktop.Request.Method = "GET";
            ctxDesktop.Request.Path = "/api/Home/Index";
            ctxDesktop.Request.QueryString = new QueryString("?device=desktop");
            httpAccessor.HttpContext = ctxDesktop;
            await timingMiddleware.InvokeAsync(ctxDesktop);
            Assert.Equal(StatusCodes.Status200OK, ctxDesktop.Response.StatusCode);

            var ctxMobile304 = new DefaultHttpContext();
            ctxMobile304.Request.Method = "GET";
            ctxMobile304.Request.Path = "/api/Home/Index";
            ctxMobile304.Request.QueryString = new QueryString("?device=mobile");
            ctxMobile304.Request.Headers.IfNoneMatch = mobileETag;
            httpAccessor.HttpContext = ctxMobile304;
            await timingMiddleware.InvokeAsync(ctxMobile304);
            Assert.Equal(StatusCodes.Status304NotModified, ctxMobile304.Response.StatusCode);
            Assert.Equal("public, max-age=60, stale-while-revalidate=300", ctxMobile304.Response.Headers.CacheControl.ToString());
            Assert.Equal(mobileETag, ctxMobile304.Response.Headers.ETag.ToString());
        }

        // Verify via GET /api/Diagnostics/db-metrics that 0 SQL queries executed on warm hits
        // Use InMemory AppDbContext for DiagnosticsController RTT probe so RTT probe itself adds 0 SQL queries
        var inMemDiagOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"diag-check-{Guid.NewGuid():N}")
            .Options;
        await using var inMemDiagDb = new AppDbContext(inMemDiagOpts);
        var metricsController = new DiagnosticsController(
            inMemDiagDb,
            telemetryStore,
            diagScope.ServiceProvider.GetRequiredService<IDistributedCache>(),
            diagScope.ServiceProvider.GetRequiredService<IConfiguration>(),
            diagScope.ServiceProvider.GetRequiredService<IRedisCacheService>());

        var metricsOk = Assert.IsType<OkObjectResult>((await metricsController.GetDbMetrics(CancellationToken.None)).Result);
        var metricsDto = Assert.IsType<DbMetricsResponseDto>(metricsOk.Value);

        Assert.Equal(0, metricsDto.TotalQueriesTracked);
        Assert.Equal(0, metricsDto.BufferedQueryCount);
        var endpointStat = Assert.Single(metricsDto.BusiestEndpointsByQueryCount);
        Assert.Equal(0, endpointStat.TotalQueries);
        Assert.Equal(0, endpointStat.AvgQueryCount);
    }

    [Fact]
    public async Task HomeService_PopulatesFallbackCategories_WhenPriorityCategoriesHaveNoProducts()
    {
        var activeCount = 0;
        var maxConcurrent = 0;
        var barrierLock = new object();
        var parallelGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var bannerService = new Mock<IBannerService>();
        bannerService.Setup(b => b.GetByPlacementAsync(It.IsAny<BannerPageCode>()))
            .ReturnsAsync(Array.Empty<BannerDto>());

        var productService = new Mock<IProductService>();
        productService
            .Setup(p => p.GetHomeCategoryProductCardsSlimAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<bool>()))
            .Returns(async (string catName, int _, bool _) =>
            {
                lock (barrierLock)
                {
                    activeCount++;
                    if (activeCount > maxConcurrent) maxConcurrent = activeCount;
                    if (activeCount >= 3) parallelGate.TrySetResult();
                }

                await parallelGate.Task.WaitAsync(TimeSpan.FromSeconds(2));

                lock (barrierLock) { activeCount--; }

                if (catName == "لوازم خانگی")
                {
                    return new List<ProductCardDto>
                    {
                        new() { Id = 999, Name = "Espresso Maker", CategoryId = 77, CategoryName = "لوازم خانگی", CoverImage = "images/products/maker.webp" }
                    };
                }

                return Array.Empty<ProductCardDto>();
            });
        productService
            .Setup(p => p.GetHomeDiscountedProductCardsSlimAsync(It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<ProductCardDto>());
        productService
            .Setup(p => p.GetHomeNewestProductCardsSlimAsync(It.IsAny<int>()))
            .ReturnsAsync(new List<ProductCardDto>
            {
                new() { Id = 999, Name = "Espresso Maker", CategoryId = 77, CategoryName = "لوازم خانگی", CoverImage = "images/products/maker.webp" }
            });

        // Use real CategoryService backed by InMemory DB to feed CategoryTree
        var inMemOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"fallback-{Guid.NewGuid():N}")
            .Options;
        await using var db = new AppDbContext(inMemOpts);
        db.Categories.Add(new Category { Id = 77, Name = "لوازم خانگی", Description = "Home" });
        db.Brands.Add(new Brand { Id = 1, Name = "Brand", Description = "B" });
        db.Products.Add(new Product { Id = 999, Name = "Espresso Maker", Description = "D", CategoryId = 77, BrandId = 1, IsActive = true, StorageLocationNote = "" });
        await db.SaveChangesAsync();

        var mapperConfig = new TypeAdapterConfig();
        new CategoryMappingProfile().Register(mapperConfig);
        var mapper = new ServiceMapper(null!, mapperConfig);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);

        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(e => e.ContentRootPath).Returns(_tempDir);
        envMock.Setup(e => e.WebRootPath).Returns(_webRootDir);
        var imageHelper = new ImageHelper(envMock.Object);

        var services = new ServiceCollection();
        services.AddSingleton(bannerService.Object);
        services.AddSingleton(productService.Object);
        services.AddSingleton<IImageHelper>(imageHelper);
        services.AddScoped(_ => new CategoryService(uow, new Mock<ICurrentUserService>().Object, mapper, imageHelper));
        using var sp = services.BuildServiceProvider();

        var homeService = new HomeService(sp.GetRequiredService<IServiceScopeFactory>(), imageHelper);
        var dto = await homeService.BuildHomeIndexAsync("desktop");

        Assert.True(maxConcurrent >= 3, $"Expected parallel scope execution >= 3 concurrent calls, observed {maxConcurrent}");
        Assert.Equal(2, dto.ProductCarousels.Count);
        Assert.Equal("لوازم خانگی", dto.ProductCarousels[0].Title);
        Assert.Equal("جدیدترین محصولات", dto.ProductCarousels[1].Title);
        Assert.Single(dto.Categories);
        Assert.Equal("لوازم خانگی", dto.Categories[0].Name);
        Assert.Equal(1, dto.Categories[0].ProductCount);
    }

    [Fact]
    public async Task ImageService_And_ImageHelper_OptimizeCategoryBannerAndThumbnailWeights()
    {
        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(e => e.ContentRootPath).Returns(_tempDir);
        envMock.Setup(e => e.WebRootPath).Returns(_webRootDir);

        var imageHelper = new ImageHelper(envMock.Object);
        var imageService = new ImageService(envMock.Object, imageHelper);

        // 1. Oversized category PNG uploaded through ImageService -> WebP max 600px, quality 78, smaller size
        var largeCategoryPng = CreateNoisyPngBytes(1800, 1200);
        var categoryDataUrl = $"data:image/png;base64,{Convert.ToBase64String(largeCategoryPng)}";
        var savedCategoryPath = await imageService.SaveBase64Image(categoryDataUrl, "images/categories");

        Assert.NotNull(savedCategoryPath);
        Assert.EndsWith(".webp", savedCategoryPath!);
        var savedCategoryBytes = await File.ReadAllBytesAsync(Path.Combine(_webRootDir, savedCategoryPath));
        Assert.True(savedCategoryBytes.Length < largeCategoryPng.Length);
        using (var catCodec = SKCodec.Create(new MemoryStream(savedCategoryBytes)))
        {
            Assert.NotNull(catCodec);
            Assert.Equal(SKEncodedImageFormat.Webp, catCodec!.EncodedFormat);
            Assert.Equal(600, catCodec.Info.Width);
            Assert.Equal(400, catCodec.Info.Height);
        }

        // 2. Banner desktop max 1440x450 & Banner mobile max 768x520
        var largeDesktopPng = CreateNoisyPngBytes(2880, 900);
        var desktopPath = await imageHelper.SaveBase64Image(
            $"data:image/png;base64,{Convert.ToBase64String(largeDesktopPng)}",
            "images/banners",
            "banner-desktop");
        using (var desktopCodec = SKCodec.Create(new MemoryStream(await File.ReadAllBytesAsync(Path.Combine(_webRootDir, desktopPath)))))
        {
            Assert.Equal(SKEncodedImageFormat.Webp, desktopCodec!.EncodedFormat);
            Assert.Equal(1440, desktopCodec.Info.Width);
            Assert.Equal(450, desktopCodec.Info.Height);
        }

        var largeMobilePng = CreateNoisyPngBytes(1536, 1040);
        var mobilePath = await imageHelper.SaveBase64Image(
            $"data:image/png;base64,{Convert.ToBase64String(largeMobilePng)}",
            "images/banners",
            "banner-mobile");
        using (var mobileCodec = SKCodec.Create(new MemoryStream(await File.ReadAllBytesAsync(Path.Combine(_webRootDir, mobilePath)))))
        {
            Assert.Equal(SKEncodedImageFormat.Webp, mobileCodec!.EncodedFormat);
            Assert.Equal(768, mobileCodec.Info.Width);
            Assert.Equal(520, mobileCodec.Info.Height);
        }

        // 3. Product image without pre-existing thumbnail -> ResolveThumbnailUrlAsync generates 400px WebP thumbnail
        var legacyProductPath = "images/products/legacy-unthumbnailed.webp";
        Directory.CreateDirectory(Path.Combine(_webRootDir, "images", "products"));
        await File.WriteAllBytesAsync(Path.Combine(_webRootDir, legacyProductPath), CreateValidWebpBytes(1000, 500));

        var resolvedThumb = await ProductCardQueryHelper.ResolveThumbnailUrlAsync(legacyProductPath, imageHelper);
        Assert.Equal("images/products/legacy-unthumbnailed_thumb.webp", resolvedThumb);
        using (var thumbCodec = SKCodec.Create(new MemoryStream(await File.ReadAllBytesAsync(Path.Combine(_webRootDir, resolvedThumb!)))))
        {
            Assert.Equal(SKEncodedImageFormat.Webp, thumbCodec!.EncodedFormat);
            Assert.Equal(400, thumbCodec.Info.Width);
            Assert.Equal(200, thumbCodec.Info.Height);
        }
    }

    [Fact]
    public void ProductCardQueryHelper_ApplySearchFilter_GeneratesSargableSqlWithoutLower()
    {
        var sqlOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost;Database=SargableCheck;Trusted_Connection=True;")
            .Options;

        using var db = new AppDbContext(sqlOptions);
        var query = ProductCardQueryHelper.ApplySearchFilter(db.Products.AsNoTracking(), "iPhone 16 Pro");
        var sql = query.ToQueryString();

        Assert.DoesNotContain("LOWER(", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProductService_HomeSections_AllowUpTo20PerSection_AndWarmHomeIndexIsSub5msP95()
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"take20-{Guid.NewGuid():N}")
            .Options;
        await using var db = new AppDbContext(opts);

        var cat = new Category { Id = 1, Name = "کالای دیجیتال", Description = "Digital" };
        var brand = new Brand { Id = 1, Name = "Brand", Description = "B" };
        db.Categories.Add(cat);
        db.Brands.Add(brand);

        var now = DateTime.UtcNow;
        for (var i = 1; i <= 25; i++)
        {
            db.Products.Add(new Product
            {
                Id = i,
                Name = $"Digital {i}",
                Description = $"Desc {i}",
                CategoryId = 1,
                BrandId = 1,
                IsActive = true,
                Status = ProductStatus.Active,
                Availability = ProductAvailability.Available,
                CreatedTime = now.AddMinutes(i),
                StorageLocationNote = string.Empty,
                Images = new List<ProductImage> { new() { ImageUrl = $"images/products/p_{i}.webp", IsPrimary = true } },
                Batches = new List<ProductInventoryBatch>
                {
                    new()
                    {
                        BatchNumber = $"B-{i}",
                        CostPrice = 200m,
                        SellingPrice = 150m,
                        Currency = "IRR",
                        PricingTier = "retail",
                        EffectiveDate = now,
                        Quantity = 5,
                        Notes = string.Empty
                    }
                }
            });
        }
        await db.SaveChangesAsync();

        var mapperConfig = new TypeAdapterConfig();
        new ProductMappingProfile().Register(mapperConfig);
        var mapper = new ServiceMapper(null!, mapperConfig);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
        var imgMock = new Mock<IImageHelper>();
        imgMock.Setup(x => x.NormalizeMediaPath(It.IsAny<string?>())).Returns<string?>(s => s);
        imgMock.Setup(x => x.GetThumbnailUrl(It.IsAny<string?>())).Returns<string?>(s => s);

        var productService = new ProductService(uow, mapper, imgMock.Object);

        Assert.Equal(20, (await productService.GetHomeCategoryProductCardsSlimAsync("کالای دیجیتال", take: 20)).Count);
        Assert.Equal(20, (await productService.GetHomeDiscountedProductCardsSlimAsync(take: 20)).Count);
        Assert.Equal(20, (await productService.GetHomeNewestProductCardsSlimAsync(take: 20)).Count);
        Assert.Equal(20, (await productService.GetHomeCategoryProductsAsync("کالای دیجیتال", take: 20)).Count);

        // Warm HomeController.Index p95 latency verification (< 5ms on warm L1 hits)
        using var memCache = new MemoryCache(new MemoryCacheOptions());
        using var homeCache = new HomeCacheService(memCache);
        var homeServiceMock = new Mock<IHomeService>();
        homeServiceMock.Setup(h => h.BuildHomeIndexAsync("desktop", It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateSampleHomeDto("bench"));

        var controller = new HomeController(homeServiceMock.Object, homeCache)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        await controller.Index("desktop"); // Warm L1

        var timingsMs = new List<double>(100);
        for (var i = 0; i < 100; i++)
        {
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            var sw = Stopwatch.StartNew();
            await controller.Index("desktop");
            sw.Stop();
            timingsMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        timingsMs.Sort();
        var p95Ms = timingsMs[(int)Math.Ceiling(0.95 * timingsMs.Count) - 1];
        Assert.True(p95Ms < 5.0, $"Expected warm p95 < 5ms, got {p95Ms:F3}ms");
    }

    private static HomeIndexDto CreateSampleHomeDto(string title) => new(
        HeroBanners: new List<HomeBannerDto>
        {
            new(1, title, null, "/", null, "images/banners/hero.webp", "image/webp", "HOME_TOP", null)
        },
        PromoBanners: Array.Empty<HomeBannerDto>(),
        ProductCarousels: Array.Empty<HomeProductCarouselDto>(),
        Categories: Array.Empty<HomeCategoryDto>());

    private static byte[] CreateValidWebpBytes(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.SteelBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Webp, 80);
        return data.ToArray();
    }

    private static byte[] CreateNoisyPngBytes(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0),
            new SKPoint(width, height),
            new[] { SKColors.DarkBlue, SKColors.Teal, SKColors.Gold, SKColors.Crimson },
            SKShaderTileMode.Clamp);
        using var bgPaint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, width, height, bgPaint);

        var rng = new Random(123);
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < 600; i++)
        {
            paint.Color = new SKColor((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), 200);
            canvas.DrawCircle(rng.Next(width), rng.Next(height), rng.Next(5, 50), paint);
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
