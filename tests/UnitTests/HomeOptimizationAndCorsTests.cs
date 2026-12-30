using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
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
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Presentation.Controllers;
using Presentation.Middleware;
using Presentation.Models;
using StackExchange.Redis;
using Xunit;

namespace UnitTests;

public class HomeOptimizationAndCorsTests : IDisposable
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

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private sealed class StubHostApplicationLifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _stopping = new();
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => _stopping.Token;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => _stopping.Cancel();
    }

    public HomeOptimizationAndCorsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"home-opt-{Guid.NewGuid():N}");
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
                // Ignore temp cleanup failures
            }
        }
    }

    [Fact]
    public void BuildHomeProductQuery_SqlServerSql_HasNoRowNumber_NoReviews_NoContentBlocks_NoDescription()
    {
        var sqlOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost;Database=HomeSqlShape;Trusted_Connection=True;")
            .Options;

        using var db = new AppDbContext(sqlOptions);
        var sql = HomeService.BuildHomeProductQuery(db, HomeService.HomeProductCandidateLimit).ToQueryString();

        Assert.DoesNotContain("ROW_NUMBER", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ProductReviews", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ProductContentBlocks", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Description", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("TOP(", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HomeCacheService_L1First_BypassesSlowOrOfflineRedis_AndIsolatesRequestAborted()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var lifetime = new StubHostApplicationLifetime();

        // Simulate hung Redis (5s delay)
        var slowRedis = new Mock<IRedisCacheService>();
        slowRedis
            .Setup(r => r.GetCachedDataAsync<HomeCacheEnvelope>(It.IsAny<string>()))
            .Returns<string>(async _ =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                return default!;
            });
        slowRedis
            .Setup(r => r.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<HomeCacheEnvelope>(), It.IsAny<TimeSpan>()))
            .Returns(async () => await Task.Delay(TimeSpan.FromSeconds(5)));

        using var cacheService = new HomeCacheService(
            memoryCache,
            slowRedis.Object,
            scopeFactory: null,
            appLifetime: lifetime);

        var buildGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var buildStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedFactoryTokenCancelledOnClientAbort = false;

        using var clientCts = new CancellationTokenSource();

        var sw = Stopwatch.StartNew();
        var callerTask = cacheService.GetOrCreateEnvelopeAsync(
            "desktop",
            async ct =>
            {
                buildStarted.TrySetResult();
                await buildGate.Task;
                observedFactoryTokenCancelledOnClientAbort = ct.IsCancellationRequested;
                return new HomeIndexDto(
                    HeroBanners: Array.Empty<HomeBannerDto>(),
                    PromoBanners: Array.Empty<HomeBannerDto>(),
                    ProductCarousels: Array.Empty<HomeProductCarouselDto>(),
                    Categories: Array.Empty<HomeCategoryDto>());
            },
            clientCts.Token);

        await buildStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        clientCts.Cancel(); // Client closes browser tab mid-build!
        buildGate.SetResult();

        var envelope = await callerTask;
        sw.Stop();

        Assert.False(observedFactoryTokenCancelledOnClientAbort);
        Assert.NotNull(envelope);
        // Must NOT wait 5 seconds for hung Redis (bounded <= ~300ms total for L2 guard read+write)
        Assert.True(sw.ElapsedMilliseconds < 1500, $"Expected fast Redis fallback, took {sw.ElapsedMilliseconds}ms");

        // Subsequent warm hit returns from L1 in < 5ms without touching Redis again
        slowRedis.Invocations.Clear();
        var warmSw = Stopwatch.StartNew();
        var warmHit = await cacheService.GetOrCreateEnvelopeAsync(
            "desktop",
            _ => throw new InvalidOperationException("Factory should not run on L1 hit."));
        warmSw.Stop();

        Assert.Same(envelope, warmHit);
        Assert.True(warmSw.ElapsedMilliseconds < 5, $"Warm hit took {warmSw.ElapsedMilliseconds}ms");
        slowRedis.Verify(r => r.GetCachedDataAsync<HomeCacheEnvelope>(It.IsAny<string>()), Times.Never);

        // ApplicationStopping must cancel the shared build token
        cacheService.Invalidate();
        var stoppingTokenObservedCancelled = false;
        var stoppingGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stoppingTask = cacheService.GetOrCreateEnvelopeAsync(
            "mobile",
            async ct =>
            {
                ct.Register(() => stoppingGate.TrySetResult());
                await stoppingGate.Task.WaitAsync(TimeSpan.FromSeconds(2));
                stoppingTokenObservedCancelled = ct.IsCancellationRequested;
                ct.ThrowIfCancellationRequested();
                return new HomeIndexDto(Array.Empty<HomeBannerDto>(), Array.Empty<HomeBannerDto>(), Array.Empty<HomeProductCarouselDto>());
            });

        lifetime.StopApplication();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stoppingTask);
        Assert.True(stoppingTokenObservedCancelled);
    }

    [Fact]
    public async Task HomeCacheWarmupService_LogsElapsedBuildTimeInMs()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var homeServiceMock = new Mock<IHomeService>();
        homeServiceMock
            .Setup(s => s.BuildHomeSnapshotsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync((
                new HomeIndexDto(Array.Empty<HomeBannerDto>(), Array.Empty<HomeBannerDto>(), Array.Empty<HomeProductCarouselDto>()),
                new HomeIndexDto(Array.Empty<HomeBannerDto>(), Array.Empty<HomeBannerDto>(), Array.Empty<HomeProductCarouselDto>())));

        var services = new ServiceCollection();
        services.AddScoped(_ => homeServiceMock.Object);
        using var sp = services.BuildServiceProvider();

        using var cacheService = new HomeCacheService(memoryCache, redisCache: null, sp.GetRequiredService<IServiceScopeFactory>());
        var logger = new CapturingLogger<HomeCacheWarmupService>();
        using var warmup = new HomeCacheWarmupService(cacheService, logger);

        await warmup.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && logger.Entries.Count == 0)
        {
            await Task.Delay(10);
        }
        await warmup.StopAsync(CancellationToken.None);

        Assert.Contains(logger.Entries, e =>
            e.Level == LogLevel.Information &&
            e.Message.Contains("ms", StringComparison.OrdinalIgnoreCase) &&
            e.Message.Contains("Home cache startup warmup populated L1 cache", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)] // Redis stopped (connection refused / offline)
    [InlineData(true)]  // Redis running / healthy in-memory mock
    public async Task HttpPipeline_HomeIndex_CategoryTree_AndCorsOn401_404_500_WorkWithRedisStoppedAndRunning(bool redisRunning)
    {
        var dbPath = Path.Combine(_tempDir, $"home-http-{redisRunning}.db");
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using (var seedDb = new SqliteTestAppDbContext(dbOptions))
        {
            await seedDb.Database.EnsureCreatedAsync();

            var topPlacement = new BannerPlacement { Id = 1, Name = "HOME TOP", Code = BannerPageCode.HOME_TOP };
            var bottomPlacement = new BannerPlacement { Id = 2, Name = "HOME BOTTOM", Code = BannerPageCode.HOME_BOTTOM };
            seedDb.BannerPlacement.AddRange(topPlacement, bottomPlacement);

            seedDb.Banners.Add(new Banner
            {
                Id = 1,
                Name = "Hero",
                Link = "/offers",
                ImageUrl = "images/banners/hero.webp",
                IsActive = true,
                BannerPlacementMaps = new List<BannerPlacementMap> { new() { BannerId = 1, PlacementId = 1 } }
            });

            var catDigital = new Category { Id = 1, Name = "کالای دیجیتال", Description = "Digital" };
            var catMobile = new Category { Id = 2, Name = "موبایل", Description = "Mobile", ParentId = 1 };
            var brand = new Brand { Id = 1, Name = "Apple", Description = "Tech" };
            seedDb.Categories.AddRange(catDigital, catMobile);
            seedDb.Brands.Add(brand);
            await seedDb.SaveChangesAsync();

            seedDb.Products.Add(new Product
            {
                Id = 1,
                Name = "iPhone 16 Pro",
                Description = "Heavy description that must not be serialized on Home/Index",
                CategoryId = catMobile.Id,
                BrandId = brand.Id,
                IsActive = true,
                Status = ProductStatus.Active,
                Availability = ProductAvailability.Available,
                StorageLocationNote = string.Empty,
                Images = new List<ProductImage> { new() { ImageUrl = "images/products/iphone.webp", IsPrimary = true } },
                ContentBlocks = new List<ProductContentBlock>
                {
                    new() { ClientId = "c1", Type = "paragraph", Text = "Heavy intro block", SortOrder = 0 }
                },
                Batches = new List<ProductInventoryBatch>
                {
                    new() { BatchNumber = "B1", CostPrice = 80_000_000m, SellingPrice = 75_000_000m, Currency = "IRR", PricingTier = "retail", EffectiveDate = DateTime.UtcNow, Quantity = 5, Notes = string.Empty }
                }
            });
            await seedDb.SaveChangesAsync();
        }

        var telemetryStore = new DbTelemetryStore();
        var httpAccessor = new HttpContextAccessor();
        var telemetryInterceptor = new DbTelemetryInterceptor(telemetryStore, httpAccessor);

        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(e => e.ContentRootPath).Returns(_tempDir);
        envMock.Setup(e => e.WebRootPath).Returns(_webRootDir);

        var imgMock = new Mock<IImageHelper>();
        imgMock.Setup(x => x.NormalizeMediaPath(It.IsAny<string?>())).Returns<string?>(s => s);
        imgMock.Setup(x => x.GetThumbnailUrl(It.IsAny<string?>())).Returns<string?>(s =>
            string.IsNullOrWhiteSpace(s) ? null : s.Replace(".webp", "_thumb.webp", StringComparison.OrdinalIgnoreCase));

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<IHttpContextAccessor>(httpAccessor);
        builder.Services.AddSingleton(telemetryStore);
        builder.Services.AddSingleton(telemetryInterceptor);
        builder.Services.AddScoped<AppDbContext>(_ => new SqliteTestAppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .AddInterceptors(telemetryInterceptor)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .Options));

        if (redisRunning)
        {
            builder.Services.AddDistributedMemoryCache();
        }
        else
        {
            // Simulate offline/unreachable Redis throwing RedisConnectionException
            var offlineDistributedCache = new Mock<IDistributedCache>();
            offlineDistributedCache
                .Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis stopped"));
            offlineDistributedCache
                .Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis stopped"));
            builder.Services.AddSingleton(offlineDistributedCache.Object);
        }

        var typeAdapterConfig = new TypeAdapterConfig();
        typeAdapterConfig.Scan(typeof(CategoryMappingProfile).Assembly);
        builder.Services.AddSingleton(typeAdapterConfig);
        builder.Services.AddScoped<IMapper, ServiceMapper>();
        builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
        builder.Services.AddSingleton<RedisCacheService>();
        builder.Services.AddSingleton<IRedisCacheService>(sp => sp.GetRequiredService<RedisCacheService>());
        builder.Services.AddSingleton<IHomeCacheService, HomeCacheService>();
        builder.Services.AddSingleton(imgMock.Object);
        builder.Services.AddScoped<ICurrentUserService>(_ => new Mock<ICurrentUserService>().Object);
        builder.Services.AddScoped<CategoryService>();
        builder.Services.AddScoped<CategoryAttributeService>();
        builder.Services.AddScoped<IHomeService, HomeService>();

        builder.Services.AddCors(options =>
        {
            options.AddPolicy("AllowSpecificOrigins", policy =>
            {
                policy.WithOrigins("https://bazarazad.shop")
                    .AllowAnyMethod()
                    .AllowAnyHeader()
                    .WithExposedHeaders("Server-Timing", "ETag")
                    .AllowCredentials();
            });
        });

        var jwtBytes = Encoding.UTF8.GetBytes("test-signing-key-with-at-least-32-utf8-bytes!!");
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = false,
                    ValidateAudience = false,
                    ValidateLifetime = true,
                    IssuerSigningKey = new SymmetricSecurityKey(jwtBytes)
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.AddRouting(o => o.LowercaseUrls = true);
        builder.Services.AddResponseCompression();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(HomeController).Assembly)
            .AddApplicationPart(typeof(TestCorsProbeController).Assembly);

        await using var app = builder.Build();
        app.UseDbServerTiming();
        app.UseCors("AllowSpecificOrigins");
        app.UseGlobalExceptionHandling();
        app.UseResponseCompression();
        app.UseStatusCodePages(async statusCodeContext =>
        {
            var httpContext = statusCodeContext.HttpContext;
            if (httpContext.Response.HasStarted || httpContext.Response.ContentLength.HasValue)
            {
                return;
            }
            httpContext.Response.ContentType = "application/json";
            await httpContext.Response.WriteAsync("{\"statusCode\":" + httpContext.Response.StatusCode + "}");
        });
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();

        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        const string origin = "https://bazarazad.shop";

        // Warm one-time EF LINQ query plan & System.Text.Json metadata while keeping HomeCacheService L1/L2 completely cold.
        await using (var warmupScope = app.Services.CreateAsyncScope())
        {
            var warmupDto = await warmupScope.ServiceProvider
                .GetRequiredService<IHomeService>()
                .BuildHomeIndexAsync("desktop");
            _ = JsonSerializer.SerializeToUtf8Bytes(warmupDto, ETagHelper.SerializerOptions);
        }

        // Pre-verify CORS on 401/404/500 first (also warms HttpClient socket + Kestrel/CORS pipeline without touching HomeCache)
        using var unauthReq = new HttpRequestMessage(HttpMethod.Get, "/api/test-cors/auth");
        unauthReq.Headers.Add("Origin", origin);
        using var unauthResp = await http.SendAsync(unauthReq);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);
        Assert.Equal(origin, unauthResp.Headers.GetValues("Access-Control-Allow-Origin").Single());

        using var notFoundReq = new HttpRequestMessage(HttpMethod.Get, "/api/does-not-exist-404");
        notFoundReq.Headers.Add("Origin", origin);
        using var notFoundResp = await http.SendAsync(notFoundReq);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
        Assert.Equal(origin, notFoundResp.Headers.GetValues("Access-Control-Allow-Origin").Single());

        using var errReq = new HttpRequestMessage(HttpMethod.Get, "/api/test-cors/boom");
        errReq.Headers.Add("Origin", origin);
        using var errResp = await http.SendAsync(errReq);
        Assert.Equal(HttpStatusCode.InternalServerError, errResp.StatusCode);
        Assert.Equal(origin, errResp.Headers.GetValues("Access-Control-Allow-Origin").Single());

        // 1. Cold GET /api/Home/Index?device=desktop (< 400ms, 3 SQL queries)
        telemetryStore.Reset();
        var coldSw = Stopwatch.StartNew();
        using var coldReq = new HttpRequestMessage(HttpMethod.Get, "/api/Home/Index?device=desktop");
        coldReq.Headers.Add("Origin", origin);
        using var coldResp = await http.SendAsync(coldReq);
        var coldBytes = await coldResp.Content.ReadAsByteArrayAsync();
        coldSw.Stop();

        Assert.Equal(HttpStatusCode.OK, coldResp.StatusCode);
        Assert.Equal(origin, coldResp.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.True(coldSw.ElapsedMilliseconds < 400, $"Cold Home/Index took {coldSw.ElapsedMilliseconds}ms");
        Assert.Equal(3, telemetryStore.GetSnapshot().TotalQueriesTracked);

        var coldJson = DecodeResponsePayload(coldResp, coldBytes);
        Assert.DoesNotContain("contentBlocks", coldJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("introSummary", coldJson, StringComparison.OrdinalIgnoreCase);
        var coldDto = JsonSerializer.Deserialize<HomeIndexDto>(coldJson, ETagHelper.SerializerOptions)!;
        Assert.NotEmpty(coldDto.ProductCarousels);
        Assert.All(coldDto.ProductCarousels, c => Assert.NotEmpty(c.Products));

        // 2. Warm GET /api/Home/Index?device=desktop (< 20ms, 0 SQL queries)
        telemetryStore.Reset();
        var warmSw = Stopwatch.StartNew();
        using var warmReq = new HttpRequestMessage(HttpMethod.Get, "/api/Home/Index?device=desktop");
        warmReq.Headers.Add("Origin", origin);
        using var warmResp = await http.SendAsync(warmReq);
        _ = await warmResp.Content.ReadAsByteArrayAsync();
        warmSw.Stop();

        Assert.Equal(HttpStatusCode.OK, warmResp.StatusCode);
        Assert.Equal(origin, warmResp.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.True(warmSw.ElapsedMilliseconds < 20, $"Warm Home/Index took {warmSw.ElapsedMilliseconds}ms");
        Assert.Equal(0, telemetryStore.GetSnapshot().TotalQueriesTracked);

        // 3. GET /api/Category/tree
        using var catReq = new HttpRequestMessage(HttpMethod.Get, "/api/Category/tree");
        catReq.Headers.Add("Origin", origin);
        using var catResp = await http.SendAsync(catReq);
        Assert.Equal(HttpStatusCode.OK, catResp.StatusCode);
        Assert.Equal(origin, catResp.Headers.GetValues("Access-Control-Allow-Origin").Single());
        var catJson = await catResp.Content.ReadAsStringAsync();
        Assert.Contains("کالای دیجیتال", catJson);
    }

    private static string DecodeResponsePayload(HttpResponseMessage response, byte[] rawBytes)
    {
        var encoding = response.Content.Headers.ContentEncoding.FirstOrDefault();
        if (string.Equals(encoding, "br", StringComparison.OrdinalIgnoreCase))
        {
            using var input = new MemoryStream(rawBytes);
            using var br = new BrotliStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(br, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        if (string.Equals(encoding, "gzip", StringComparison.OrdinalIgnoreCase))
        {
            using var input = new MemoryStream(rawBytes);
            using var gz = new GZipStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(gz, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        return Encoding.UTF8.GetString(rawBytes);
    }
}

[ApiController]
[Route("api/test-cors")]
public sealed class TestCorsProbeController : ControllerBase
{
    [Microsoft.AspNetCore.Authorization.Authorize]
    [HttpGet("auth")]
    public IActionResult Protected() => Ok();

    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    [HttpGet("boom")]
    public IActionResult Boom() => throw new Exception("Simulated unhandled exception");
}
