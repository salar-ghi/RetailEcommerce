using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Presentation.Controllers;
using Presentation.HealthChecks;
using Presentation.Helpers;
using SkiaSharp;
using Xunit;
using Xunit.Abstractions;

namespace UnitTests;

public class HomeScaleAndCompressionUpgradeTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _webRootDir;
    private readonly ITestOutputHelper _output;

    public HomeScaleAndCompressionUpgradeTests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), $"home-scale-{Guid.NewGuid():N}");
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
    public async Task HomeController_Index_ServesPreCompressedBrotliGzipAndIdentity_WithoutDoubleCompression()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        using var homeCache = new HomeCacheService(memoryCache);

        var homeDto = CreateFullHomeDto(productCountPerCarousel: 10, bannerCount: 10);
        var homeServiceMock = new Mock<IHomeService>();
        homeServiceMock
            .Setup(s => s.BuildHomeIndexAsync("desktop", It.IsAny<CancellationToken>()))
            .ReturnsAsync(homeDto);

        var controller = new HomeController(homeServiceMock.Object, homeCache);

        // 1. Accept-Encoding: gzip, deflate, br -> Brotli wins ("br" > "gzip" > identity)
        var brCtx = new DefaultHttpContext();
        brCtx.Request.Headers.AcceptEncoding = "gzip, deflate, br";
        brCtx.Response.Body = new MemoryStream();
        controller.ControllerContext = new ControllerContext { HttpContext = brCtx };

        Assert.IsType<EmptyResult>(await controller.Index("desktop"));
        Assert.Equal(StatusCodes.Status200OK, brCtx.Response.StatusCode);
        Assert.Equal("application/json; charset=utf-8", brCtx.Response.ContentType);
        Assert.Equal("br", brCtx.Response.Headers.ContentEncoding.ToString());
        Assert.Equal("Accept-Encoding", brCtx.Response.Headers.Vary.ToString());
        Assert.Equal(HttpCachingHelper.HomePublicCacheControlValue, brCtx.Response.Headers.CacheControl.ToString());
        var etag = brCtx.Response.Headers.ETag.ToString();
        Assert.False(string.IsNullOrWhiteSpace(etag));

        var rawBrBytes = ((MemoryStream)brCtx.Response.Body).ToArray();
        Assert.Equal(rawBrBytes.Length, brCtx.Response.ContentLength);
        var brJson = DecompressBrotli(rawBrBytes);
        var decodedBr = JsonSerializer.Deserialize<HomeIndexDto>(brJson, ETagHelper.SerializerOptions);
        Assert.NotNull(decodedBr);
        Assert.Equal(5, decodedBr!.ProductCarousels.Count);

        // 2. Accept-Encoding: br;q=0, gzip;q=1.0 -> quality=0 rejects br, selects gzip
        var gzipCtx = new DefaultHttpContext();
        gzipCtx.Request.Headers.AcceptEncoding = "br;q=0, gzip;q=1.0";
        gzipCtx.Response.Body = new MemoryStream();
        controller.ControllerContext = new ControllerContext { HttpContext = gzipCtx };

        Assert.IsType<EmptyResult>(await controller.Index("desktop"));
        Assert.Equal("gzip", gzipCtx.Response.Headers.ContentEncoding.ToString());
        Assert.Equal("Accept-Encoding", gzipCtx.Response.Headers.Vary.ToString());
        var rawGzipBytes = ((MemoryStream)gzipCtx.Response.Body).ToArray();
        Assert.Equal(rawGzipBytes.Length, gzipCtx.Response.ContentLength);
        var gzipJson = DecompressGzip(rawGzipBytes);
        Assert.Equal(brJson, gzipJson);

        // 3. No Accept-Encoding -> identity UTF-8 JSON without Content-Encoding
        var idCtx = new DefaultHttpContext();
        idCtx.Response.Body = new MemoryStream();
        controller.ControllerContext = new ControllerContext { HttpContext = idCtx };

        Assert.IsType<EmptyResult>(await controller.Index("desktop"));
        Assert.True(string.IsNullOrEmpty(idCtx.Response.Headers.ContentEncoding.ToString()));
        Assert.Equal("Accept-Encoding", idCtx.Response.Headers.Vary.ToString());
        var rawIdBytes = ((MemoryStream)idCtx.Response.Body).ToArray();
        Assert.Equal(rawIdBytes.Length, idCtx.Response.ContentLength);
        Assert.Equal(brJson, Encoding.UTF8.GetString(rawIdBytes));

        // 4. If-None-Match -> 304 Not Modified with empty body + Cache-Control + ETag + Vary
        var notModifiedCtx = new DefaultHttpContext();
        notModifiedCtx.Request.Headers.IfNoneMatch = etag;
        notModifiedCtx.Response.Body = new MemoryStream();
        controller.ControllerContext = new ControllerContext { HttpContext = notModifiedCtx };

        var notModifiedRes = Assert.IsType<StatusCodeResult>(await controller.Index("desktop"));
        Assert.Equal(StatusCodes.Status304NotModified, notModifiedRes.StatusCode);
        Assert.Equal(etag, notModifiedCtx.Response.Headers.ETag.ToString());
        Assert.Equal("Accept-Encoding", notModifiedCtx.Response.Headers.Vary.ToString());
        Assert.Equal(HttpCachingHelper.HomePublicCacheControlValue, notModifiedCtx.Response.Headers.CacheControl.ToString());
        Assert.Equal(0, notModifiedCtx.Response.Body.Length);

        // 5. Real ResponseCompressionMiddleware must NOT double-compress when Content-Encoding is already set
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/json"]);
        });
        using var sp = services.BuildServiceProvider();

        var rcOptions = sp.GetRequiredService<IOptions<ResponseCompressionOptions>>();
        var rcProvider = new ResponseCompressionProvider(sp, rcOptions);
        var rcMiddleware = new ResponseCompressionMiddleware(
            async ctx =>
            {
                var ctrl = new HomeController(homeServiceMock.Object, homeCache)
                {
                    ControllerContext = new ControllerContext { HttpContext = ctx }
                };
                await ctrl.Index("desktop", ctx.RequestAborted);
            },
            rcProvider);

        var pipelineCtx = new DefaultHttpContext { RequestServices = sp };
        pipelineCtx.Request.Method = "GET";
        pipelineCtx.Request.Headers.AcceptEncoding = "br";
        pipelineCtx.Response.Body = new MemoryStream();

        await rcMiddleware.Invoke(pipelineCtx);

        Assert.Equal("br", pipelineCtx.Response.Headers.ContentEncoding.ToString());
        var pipelineBytes = ((MemoryStream)pipelineCtx.Response.Body).ToArray();
        Assert.Equal(rawBrBytes, pipelineBytes); // Exact same pre-compressed bytes (NOT double compressed!)
        Assert.Equal(brJson, DecompressBrotli(pipelineBytes));
    }

    [Fact]
    public async Task HomeCacheEnvelope_RedisSerialization_OmitsPreCompressedBytes_AndHydratesOnceFromL2()
    {
        var dto = CreateFullHomeDto(productCountPerCarousel: 2, bannerCount: 2);
        var envelope = HomeCacheEnvelope.Create(dto, DateTimeOffset.UtcNow);

        Assert.True(envelope.HasPreEncodedBytes);
        Assert.True(envelope.JsonBytes.Length > 0);
        Assert.True(envelope.BrotliBytes.Length > 0);
        Assert.True(envelope.GzipBytes.Length > 0);

        // RedisCacheService JSON options must exclude JsonBytes, BrotliBytes, GzipBytes
        var redisJsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            ReferenceHandler = ReferenceHandler.IgnoreCycles
        };
        var redisJson = JsonSerializer.Serialize(envelope, redisJsonOptions);
        Assert.DoesNotContain("jsonBytes", redisJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("brotliBytes", redisJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gzipBytes", redisJson, StringComparison.OrdinalIgnoreCase);

        // Simulate L1 miss + L2 Redis hit returning deserialized envelope without byte arrays
        var l2Deserialized = JsonSerializer.Deserialize<HomeCacheEnvelope>(redisJson, redisJsonOptions)!;
        Assert.False(l2Deserialized.HasPreEncodedBytes);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisMock = new Mock<IRedisCacheService>();
        redisMock.Setup(r => r.GetCachedDataAsync<HomeCacheEnvelope>(HomeCacheService.DesktopCacheKey))
            .ReturnsAsync(l2Deserialized);

        using var homeCache = new HomeCacheService(memoryCache, redisMock.Object);
        var sqlCalls = 0;

        var hydrated = await homeCache.GetOrCreateEnvelopeAsync("desktop", _ =>
        {
            Interlocked.Increment(ref sqlCalls);
            return Task.FromResult(dto);
        });

        Assert.Equal(0, sqlCalls);
        Assert.Equal(envelope.ETag, hydrated.ETag);
        Assert.True(hydrated.HasPreEncodedBytes);
        Assert.True(memoryCache.TryGetValue<HomeCacheEnvelope>(HomeCacheService.DesktopCacheKey, out var cachedL1));
        Assert.True(cachedL1!.HasPreEncodedBytes);
    }

    [Fact]
    public async Task HomeService_BuildHomeSnapshotsAsync_QueriesOnceForBothDevices_ThrottlesScopesTo4_AndBuildsCompactCategoryTree()
    {
        var activeCalls = 0;
        var maxConcurrentCalls = 0;
        var countLock = new object();

        async Task TrackConcurrencyAsync(Func<Task> action)
        {
            lock (countLock)
            {
                activeCalls++;
                if (activeCalls > maxConcurrentCalls) maxConcurrentCalls = activeCalls;
            }

            try
            {
                await Task.Delay(25);
                await action();
            }
            finally
            {
                lock (countLock) { activeCalls--; }
            }
        }

        var bannerService = new Mock<IBannerService>();
        bannerService.Setup(b => b.GetByPlacementAsync(BannerPageCode.HOME_TOP))
            .Returns(async () =>
            {
                var list = new List<BannerDto>();
                await TrackConcurrencyAsync(() =>
                {
                    list.Add(new BannerDto
                    {
                        Id = 1,
                        Name = "Hero",
                        Link = "/offers",
                        ImageUrl = "images/banners/hero-desktop.webp",
                        MobileImageUrl = "images/banners/hero-mobile.webp",
                        Placements = new List<PlacementDto> { new() { Id = 1, Code = nameof(BannerPageCode.HOME_TOP), Name = "Top" } }
                    });
                    return Task.CompletedTask;
                });
                return list;
            });
        bannerService.Setup(b => b.GetByPlacementAsync(BannerPageCode.HOME_BOTTOM))
            .Returns(async () =>
            {
                var list = new List<BannerDto>();
                await TrackConcurrencyAsync(() =>
                {
                    list.Add(new BannerDto
                    {
                        Id = 2,
                        Name = "Promo",
                        Link = "/promo",
                        ImageUrl = "images/banners/promo-desktop.webp",
                        MobileImageUrl = "images/banners/promo-mobile.webp",
                        Placements = new List<PlacementDto> { new() { Id = 2, Code = nameof(BannerPageCode.HOME_BOTTOM), Name = "Bottom" } }
                    });
                    return Task.CompletedTask;
                });
                return list;
            });

        var productService = new Mock<IProductService>();
        productService
            .Setup(p => p.GetHomeCategoryProductCardsSlimAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<bool>()))
            .Returns(async (string cat, int _, bool _) =>
            {
                IReadOnlyList<ProductCardDto> result = Array.Empty<ProductCardDto>();
                await TrackConcurrencyAsync(() =>
                {
                    result = new List<ProductCardDto>
                    {
                        new() { Id = Math.Abs(cat.GetHashCode()) % 1000 + 1, Name = $"{cat} Item", CategoryId = 1, CategoryName = cat, CoverImage = "images/products/p_thumb.webp" }
                    };
                    return Task.CompletedTask;
                });
                return result;
            });
        productService.Setup(p => p.GetHomeDiscountedProductCardsSlimAsync(It.IsAny<int>()))
            .Returns(async () =>
            {
                IReadOnlyList<ProductCardDto> result = Array.Empty<ProductCardDto>();
                await TrackConcurrencyAsync(() =>
                {
                    result = new List<ProductCardDto>
                    {
                        new() { Id = 500, Name = "Discounted", CategoryId = 1, CategoryName = "کالای دیجیتال", CoverImage = "images/products/d_thumb.webp", Price = 100, DiscountPrice = 80, DiscountPercentage = 20 }
                    };
                    return Task.CompletedTask;
                });
                return result;
            });
        productService.Setup(p => p.GetHomeNewestProductCardsSlimAsync(It.IsAny<int>()))
            .Returns(async () =>
            {
                IReadOnlyList<ProductCardDto> result = Array.Empty<ProductCardDto>();
                await TrackConcurrencyAsync(() =>
                {
                    result = new List<ProductCardDto>
                    {
                        new() { Id = 600, Name = "Newest", CategoryId = 1, CategoryName = "کالای دیجیتال", CoverImage = "images/products/n_thumb.webp", IsNew = true }
                    };
                    return Task.CompletedTask;
                });
                return result;
            });

        var inMemOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"tree-snap-{Guid.NewGuid():N}")
            .Options;
        await using var db = new AppDbContext(inMemOpts);
        db.Categories.AddRange(
            new Category { Id = 1, Name = "کالای دیجیتال", Description = "Digital" },
            new Category { Id = 2, Name = "موبایل", Description = "Mobile", ParentId = 1 });
        db.Brands.Add(new Brand { Id = 1, Name = "Brand", Description = "B" });
        db.Products.Add(new Product { Id = 1, Name = "Phone", Description = "D", CategoryId = 2, BrandId = 1, IsActive = true, StorageLocationNote = "" });
        await db.SaveChangesAsync();

        var mapperConfig = new TypeAdapterConfig();
        new CategoryMappingProfile().Register(mapperConfig);
        var mapper = new ServiceMapper(null!, mapperConfig);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);

        var imageHelperMock = new Mock<IImageHelper>();
        imageHelperMock.Setup(x => x.NormalizeMediaPath(It.IsAny<string?>())).Returns<string?>(s => s);
        imageHelperMock.Setup(x => x.GetThumbnailUrl(It.IsAny<string?>())).Returns<string?>(s => s);

        var services = new ServiceCollection();
        services.AddSingleton(bannerService.Object);
        services.AddSingleton(productService.Object);
        services.AddSingleton(imageHelperMock.Object);
        services.AddScoped(_ => new CategoryService(uow, new Mock<ICurrentUserService>().Object, mapper, imageHelperMock.Object));
        using var sp = services.BuildServiceProvider();

        var homeService = new HomeService(sp.GetRequiredService<IServiceScopeFactory>(), imageHelperMock.Object);

        var (desktop, mobile) = await homeService.BuildHomeSnapshotsAsync();

        Assert.InRange(maxConcurrentCalls, 1, 4);
        Assert.Equal("images/banners/hero-desktop.webp", Assert.Single(desktop.HeroBanners).ImageUrl);
        Assert.Equal("images/banners/hero-mobile.webp", Assert.Single(mobile.HeroBanners).ImageUrl);
        Assert.Equal("images/banners/promo-desktop.webp", Assert.Single(desktop.PromoBanners).ImageUrl);
        Assert.Equal("images/banners/promo-mobile.webp", Assert.Single(mobile.PromoBanners).ImageUrl);
        Assert.Same(desktop.ProductCarousels, mobile.ProductCarousels);
        Assert.Same(desktop.Categories, mobile.Categories);
        Assert.Same(desktop.CategoryTree, mobile.CategoryTree);

        // Compact CategoryTree verification
        var rootNode = Assert.Single(desktop.CategoryTree);
        Assert.Equal(1, rootNode.Id);
        Assert.Equal("کالای دیجیتال", rootNode.Name);
        Assert.Null(rootNode.ParentId);
        Assert.Equal(1, rootNode.TotalProductCount);
        var childNode = Assert.Single(rootNode.Children);
        Assert.Equal(2, childNode.Id);
        Assert.Equal(1, childNode.ParentId);
        Assert.Equal(1, childNode.TotalProductCount);

        // Both desktop and mobile were built from a SINGLE shared fetch
        bannerService.Verify(b => b.GetByPlacementAsync(BannerPageCode.HOME_TOP), Times.Once);
        bannerService.Verify(b => b.GetByPlacementAsync(BannerPageCode.HOME_BOTTOM), Times.Once);
        productService.Verify(p => p.GetHomeDiscountedProductCardsSlimAsync(It.IsAny<int>()), Times.Once);
        productService.Verify(p => p.GetHomeNewestProductCardsSlimAsync(It.IsAny<int>()), Times.Once);
        productService.Verify(p => p.GetHomeCategoryProductCardsSlimAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<bool>()), Times.Exactly(3));
    }

    [Fact]
    public async Task HomeCacheWarmupService_And_ScheduleDebouncedPreWarm_CallBuildHomeSnapshotsOnce_AndPopulateBothAtomically()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var snapshotCalls = 0;
        var singleDeviceCalls = 0;
        var warmedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var homeServiceMock = new Mock<IHomeService>();
        homeServiceMock
            .Setup(s => s.BuildHomeSnapshotsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                Interlocked.Increment(ref snapshotCalls);
                warmedSignal.TrySetResult();
                return (
                    CreateFullHomeDto(2, 2, "desktop-v1"),
                    CreateFullHomeDto(2, 2, "mobile-v1"));
            });
        homeServiceMock
            .Setup(s => s.BuildHomeIndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                Interlocked.Increment(ref singleDeviceCalls);
                return CreateFullHomeDto(2, 2, "single");
            });

        var services = new ServiceCollection();
        services.AddScoped(_ => homeServiceMock.Object);
        using var sp = services.BuildServiceProvider();

        using var cacheService = new HomeCacheService(
            memoryCache,
            redisCache: null,
            sp.GetRequiredService<IServiceScopeFactory>(),
            preWarmDebounceDelay: TimeSpan.FromMilliseconds(50));

        // 1. Startup warmup calls BuildHomeSnapshotsAsync once and populates both desktop & mobile with pre-encoded bytes
        using var warmup = new HomeCacheWarmupService(cacheService, NullLogger<HomeCacheWarmupService>.Instance);
        await warmup.StartAsync(CancellationToken.None);
        await warmedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await warmup.StopAsync(CancellationToken.None);

        Assert.Equal(1, snapshotCalls);
        Assert.Equal(0, singleDeviceCalls);

        var desktopEnv = await cacheService.GetEnvelopeAsync("desktop");
        var mobileEnv = await cacheService.GetEnvelopeAsync("mobile");
        Assert.NotNull(desktopEnv);
        Assert.NotNull(mobileEnv);
        Assert.True(desktopEnv!.HasPreEncodedBytes);
        Assert.True(mobileEnv!.HasPreEncodedBytes);
        Assert.Equal("desktop-v1 1", desktopEnv.Payload.HeroBanners[0].Title);
        Assert.Equal("mobile-v1 1", mobileEnv.Payload.HeroBanners[0].Title);

        // 2. Debounced pre-warm after InvalidateAsync calls BuildHomeSnapshotsAsync once and repopulates both
        warmedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await cacheService.InvalidateAsync();
        await warmedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(40);

        Assert.Equal(2, snapshotCalls);
        Assert.Equal(0, singleDeviceCalls);
        Assert.NotNull(await cacheService.GetEnvelopeAsync("desktop"));
        Assert.NotNull(await cacheService.GetEnvelopeAsync("mobile"));
    }

    [Fact]
    public async Task ImageHelper_DoesNotScanSiblingFiles_CachesThumbnailExistence_AndAppliesAllResizePresets()
    {
        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(e => e.ContentRootPath).Returns(_tempDir);
        envMock.Setup(e => e.WebRootPath).Returns(_webRootDir);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var helper = new ImageHelper(envMock.Object, memoryCache);

        // 1. Upload does NOT scan sibling files in the target folder (even an exclusively locked sibling file!)
        var productsDir = Path.Combine(_webRootDir, "images", "products");
        Directory.CreateDirectory(productsDir);
        var lockedSiblingPath = Path.Combine(productsDir, "locked-sibling.webp");
        await File.WriteAllBytesAsync(lockedSiblingPath, CreateValidWebpBytes(50, 50));

        var pngBytes = CreateNoisyPngBytes(900, 900);
        var pngDataUrl = $"data:image/png;base64,{Convert.ToBase64String(pngBytes)}";

        string savedUrl;
        using (new FileStream(lockedSiblingPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // If FindExistingImagePathAsync called Directory.EnumerateFiles + File.ReadAllBytesAsync, this would throw IOException!
            savedUrl = await helper.SaveBase64Image(pngDataUrl, "images/products", "product");
        }

        Assert.StartsWith("images/products/product-", savedUrl);
        Assert.EndsWith(".webp", savedUrl);

        // 2. Thumbnail existence check is cached (survives direct File.Delete on disk until DeleteImageAsync invalidates it)
        var thumbUrl = helper.GetThumbnailUrl(savedUrl);
        Assert.EndsWith("_thumb.webp", thumbUrl!);
        var thumbDiskPath = Path.Combine(_webRootDir, thumbUrl!);
        Assert.True(File.Exists(thumbDiskPath));

        // Delete thumbnail directly on disk bypassing ImageHelper -> cached check still returns thumbUrl (zero disk I/O)
        File.Delete(thumbDiskPath);
        Assert.Equal(thumbUrl, helper.GetThumbnailUrl(savedUrl));

        // Also works across a second scoped ImageHelper instance sharing IMemoryCache
        var scopedHelper = new ImageHelper(envMock.Object, memoryCache);
        Assert.Equal(thumbUrl, scopedHelper.GetThumbnailUrl(savedUrl));

        // DeleteImageAsync invalidates cache -> falls back to main URL
        await helper.DeleteImageAsync(savedUrl);
        Assert.Equal(savedUrl, helper.GetThumbnailUrl(savedUrl));

        // 3. Verify all ResolveDefaultOptions resize presets:
        //    desktop banner <= 1440x450, mobile banner <= 768x520, product thumb <= 400x400, category icon <= 128x128
        var desktopBannerPath = await helper.SaveBase64Image(
            $"data:image/png;base64,{Convert.ToBase64String(CreateNoisyPngBytes(2880, 900))}",
            "images/banners",
            "banner-desktop");
        using (var dCodec = SKCodec.Create(Path.Combine(_webRootDir, desktopBannerPath)))
        {
            Assert.Equal(1440, dCodec!.Info.Width);
            Assert.Equal(450, dCodec.Info.Height);
        }

        var mobileBannerPath = await helper.SaveBase64Image(
            $"data:image/png;base64,{Convert.ToBase64String(CreateNoisyPngBytes(1536, 1040))}",
            "images/banners",
            "banner-mobile");
        using (var mCodec = SKCodec.Create(Path.Combine(_webRootDir, mobileBannerPath)))
        {
            Assert.Equal(768, mCodec!.Info.Width);
            Assert.Equal(520, mCodec.Info.Height);
        }

        var categoryIconPath = await helper.SaveBase64Image(
            $"data:image/png;base64,{Convert.ToBase64String(CreateNoisyPngBytes(512, 512))}",
            "images/categories",
            "category");
        using (var cCodec = SKCodec.Create(Path.Combine(_webRootDir, categoryIconPath)))
        {
            Assert.Equal(128, cCodec!.Info.Width);
            Assert.Equal(128, cCodec.Info.Height);
        }

        var productPath = await helper.SaveBase64Image(
            $"data:image/png;base64,{Convert.ToBase64String(CreateNoisyPngBytes(1000, 1000))}",
            "images/products",
            "product");
        var productThumbPath = helper.GetThumbnailUrl(productPath)!;
        using (var tCodec = SKCodec.Create(Path.Combine(_webRootDir, productThumbPath)))
        {
            Assert.Equal(400, tCodec!.Info.Width);
            Assert.Equal(400, tCodec.Info.Height);
        }
    }

    [Fact]
    public async Task HomeController_Index_50ProductsAnd10Banners_ProducesBrotliUnder10KB_AndServesFromL1InUnder2ms()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        using var homeCache = new HomeCacheService(memoryCache);

        var realisticHomeDto = CreateFullHomeDto(productCountPerCarousel: 10, bannerCount: 10);
        var homeServiceMock = new Mock<IHomeService>();
        homeServiceMock
            .Setup(s => s.BuildHomeIndexAsync("desktop", It.IsAny<CancellationToken>()))
            .ReturnsAsync(realisticHomeDto);

        var controller = new HomeController(homeServiceMock.Object, homeCache);

        // Warm L1 and verify Brotli response size < 10 KB for 50 products + 10 banners + categories + categoryTree
        var warmCtx = new DefaultHttpContext();
        warmCtx.Request.Headers.AcceptEncoding = "br";
        warmCtx.Response.Body = new MemoryStream();
        controller.ControllerContext = new ControllerContext { HttpContext = warmCtx };

        await controller.Index("desktop");
        var brBytes = ((MemoryStream)warmCtx.Response.Body).ToArray();
        Assert.True(
            brBytes.Length < 10 * 1024,
            $"Expected Brotli payload for 50 products + 10 banners to be < 10 KB, got {brBytes.Length} bytes.");

        // Verify Home/Index JSON omits bloated/forbidden fields
        var json = DecompressBrotli(brBytes);
        Assert.DoesNotContain("imageBase64", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contentBlocks", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("additionalImages", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"attributes\"", json, StringComparison.OrdinalIgnoreCase);

        // Benchmark 200 L1 cache reads (p95 < 2 ms)
        var timingsMs = new List<double>(200);
        for (var i = 0; i < 200; i++)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Headers.AcceptEncoding = "br";
            ctx.Response.Body = new MemoryStream();
            controller.ControllerContext = new ControllerContext { HttpContext = ctx };

            var sw = Stopwatch.StartNew();
            await controller.Index("desktop");
            sw.Stop();
            timingsMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        timingsMs.Sort();
        var p95Ms = timingsMs[(int)Math.Ceiling(0.95 * timingsMs.Count) - 1];
        _output.WriteLine($"50 products + 10 banners Brotli size: {brBytes.Length} bytes, L1 cache p95: {p95Ms:F4} ms");
        Assert.True(p95Ms < 2.0, $"Expected L1 cached HomeController.Index p95 < 2.0 ms, got {p95Ms:F3} ms");
    }

    [Fact]
    public void ProgramCs_EnforcesMiddlewareOrder_NoGlobalBuffering_GatedSwaggerAndHttps_AndHealthEndpoints()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "External", "Presentation", "Program.cs")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        var programCs = File.ReadAllText(Path.Combine(dir!.FullName, "src", "External", "Presentation", "Program.cs"));

        Assert.DoesNotContain("EnableBuffering", programCs, StringComparison.Ordinal);

        var forwardedIdx = programCs.IndexOf("app.UseForwardedHeaders();", StringComparison.Ordinal);
        var httpsIdx = programCs.IndexOf("app.UseHttpsRedirection();", StringComparison.Ordinal);
        var timingIdx = programCs.IndexOf("app.UseDbServerTiming();", StringComparison.Ordinal);
        var exceptionIdx = programCs.IndexOf("app.UseGlobalExceptionHandling();", StringComparison.Ordinal);
        var compressionIdx = programCs.IndexOf("app.UseResponseCompression();", StringComparison.Ordinal);
        var corsIdx = programCs.IndexOf("app.UseCors(\"AllowSpecificOrigins\");", StringComparison.Ordinal);
        var staticFilesIdx = programCs.IndexOf("app.UseStaticFiles(", StringComparison.Ordinal);
        var statusPagesIdx = programCs.IndexOf("app.UseStatusCodePages(", StringComparison.Ordinal);
        var routingIdx = programCs.IndexOf("app.UseRouting();", StringComparison.Ordinal);
        var mapControllersIdx = programCs.IndexOf("app.MapControllers();", StringComparison.Ordinal);

        Assert.True(forwardedIdx > 0);
        Assert.True(forwardedIdx < httpsIdx);
        Assert.True(forwardedIdx < timingIdx);
        Assert.True(timingIdx < exceptionIdx);
        Assert.True(compressionIdx < staticFilesIdx);
        Assert.True(corsIdx < staticFilesIdx);
        Assert.True(staticFilesIdx < statusPagesIdx);
        Assert.True(statusPagesIdx < routingIdx);
        Assert.True(compressionIdx < mapControllersIdx);

        Assert.Contains("Networking:UseHttpsRedirection", programCs, StringComparison.Ordinal);
        Assert.Contains("Swagger:Enabled", programCs, StringComparison.Ordinal);
        Assert.Contains("/health/live", programCs, StringComparison.Ordinal);
        Assert.Contains("/health/ready", programCs, StringComparison.Ordinal);
    }

    [Fact]
    public void AppDbContext_SqlModel_ContainsAllHomeAndCatalogCoveringIndexes_WithZeroPendingChanges()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost;Database=IndexVerify;Trusted_Connection=True;")
            .Options;

        using var db = new AppDbContext(options);
        Assert.False(db.Database.HasPendingModelChanges(), "EF Core model has pending changes not reflected in migrations/snapshot.");

        var model = db.GetService<IDesignTimeModel>().Model;

        void AssertIndex(Type entityType, string[] columns, bool[]? descending = null, string? expectedFilter = null)
        {
            var et = model.FindEntityType(entityType)!;
            var match = et.GetIndexes().FirstOrDefault(i => i.Properties.Select(p => p.Name).SequenceEqual(columns));
            Assert.True(match != null, $"Missing index ({string.Join(", ", columns)}) on {entityType.Name}");
            if (descending != null)
            {
                Assert.Equal(descending, match!.IsDescending);
            }
            if (expectedFilter != null)
            {
                Assert.Equal(expectedFilter, match!.GetFilter());
            }
        }

        AssertIndex(typeof(Product), ["IsActive", "IsDeleted", "CategoryId", "CreatedTime", "Id"], [false, false, false, true, true]);
        AssertIndex(typeof(Product), ["IsActive", "IsDeleted", "Id"], [false, false, true]);
        AssertIndex(typeof(Product), ["IsActive", "IsDeleted", "CreatedTime", "Id"], [false, false, true, true]);
        AssertIndex(typeof(ProductInventoryBatch), ["ProductId", "IsDeleted", "SellingPrice", "CostPrice"]);
        AssertIndex(typeof(ProductInventoryBatch), ["IsDeleted", "SellingPrice", "CostPrice", "ProductId"], expectedFilter: "[IsDeleted] = 0 AND [SellingPrice] > 0");
        AssertIndex(typeof(Banner), ["IsActive", "IsDeleted"]);
        AssertIndex(typeof(BannerPlacementMap), ["PlacementId", "BannerId"]);
    }

    [Fact]
    public async Task ReadinessHealthChecks_HandleHealthyAndFailingDependenciesWithinTimeout()
    {
        var inMemOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"health-{Guid.NewGuid():N}")
            .Options;

        var services = new ServiceCollection();
        services.AddScoped(_ => new AppDbContext(inMemOpts));
        using var sp = services.BuildServiceProvider();

        var sqlCheck = new SqlReadinessHealthCheck(sp.GetRequiredService<IServiceScopeFactory>());
        var sqlResult = await sqlCheck.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, sqlResult.Status);

        var noRedisConfig = new ConfigurationBuilder().Build();
        var redisCheckFallback = new RedisReadinessHealthCheck(new Mock<IDistributedCache>().Object, noRedisConfig);
        Assert.Equal(HealthStatus.Healthy, (await redisCheckFallback.CheckHealthAsync(new HealthCheckContext())).Status);

        var withRedisConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:RedisConnection"] = "127.0.0.1:6379" })
            .Build();
        var failingCache = new Mock<IDistributedCache>();
        failingCache.Setup(c => c.GetAsync("__health_ready__", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("Redis down"));

        var redisCheckDown = new RedisReadinessHealthCheck(failingCache.Object, withRedisConfig);
        Assert.Equal(HealthStatus.Unhealthy, (await redisCheckDown.CheckHealthAsync(new HealthCheckContext())).Status);
    }

    private static HomeIndexDto CreateFullHomeDto(int productCountPerCarousel, int bannerCount, string bannerTitlePrefix = "Banner")
    {
        var heroCount = Math.Max(1, bannerCount * 6 / 10);
        var promoCount = Math.Max(0, bannerCount - heroCount);

        var heroBanners = Enumerable.Range(1, heroCount).Select(i => new HomeBannerDto(
            Id: i,
            Title: $"{bannerTitlePrefix} {i}",
            Description: null,
            Link: $"/b/{i}",
            ImageBase64: null,
            ImageUrl: $"images/banners/hero-{i}.webp",
            MimeType: "image/webp",
            Position: "HOME_TOP",
            BackgroundColor: null,
            Device: "desktop")).ToList();

        var promoBanners = Enumerable.Range(1, promoCount).Select(i => new HomeBannerDto(
            Id: heroCount + i,
            Title: $"Promo {i}",
            Description: null,
            Link: $"/p/{i}",
            ImageBase64: null,
            ImageUrl: $"images/banners/promo-{i}.webp",
            MimeType: "image/webp",
            Position: "HOME_BOTTOM",
            BackgroundColor: null,
            Device: "desktop")).ToList();

        var now = new DateTime(2026, 12, 27, 8, 0, 0, DateTimeKind.Utc);
        var carousels = Enumerable.Range(1, 5).Select(c => new HomeProductCarouselDto(
            Id: c,
            Title: $"Section {c}",
            ViewAllLink: $"/category/sec-{c}",
            Variant: c == 3 ? "special" : "default",
            Products: Enumerable.Range(1, productCountPerCarousel).Select(p =>
            {
                var id = (c - 1) * 100 + p;
                return new ProductCardDto
                {
                    Id = id,
                    Name = $"Product {id}",
                    BrandName = "Brand",
                    CategoryId = c,
                    CategoryName = $"Cat {c}",
                    CoverImage = $"images/products/p{id}_thumb.webp",
                    ThumbnailUrl = $"images/products/p{id}_thumb.webp",
                    Price = 150000m,
                    DiscountPrice = c == 3 ? 120000m : null,
                    DiscountPercentage = c == 3 ? 20 : null,
                    PricingStrategy = "fifo",
                    Rating = 4.5m,
                    ReviewCount = 12,
                    StockQuantity = 10,
                    IsInStock = true,
                    Availability = "available",
                    IsNew = c == 5,
                    CreatedAt = now,
                    HasIntroduction = false
                };
            }).ToList())).ToList();

        var categories = Enumerable.Range(1, 5).Select(c => new HomeCategoryDto(
            Id: c,
            Name: $"Category {c}",
            Slug: $"cat-{c}",
            Image: $"images/categories/c{c}.webp",
            ThumbnailUrl: $"images/categories/c{c}_thumb.webp",
            ProductCount: 20)).ToList();

        var tree = Enumerable.Range(1, 5).Select(c => new HomeCategoryTreeNodeDto(
            Id: c,
            Name: $"Category {c}",
            Slug: $"cat-{c}",
            ParentId: null,
            TotalProductCount: 20,
            Children: new[]
            {
                new HomeCategoryTreeNodeDto(100 + c, $"Sub {c}", $"sub-{c}", c, 10)
            })).ToList();

        return new HomeIndexDto(heroBanners, promoBanners, carousels, categories, tree);
    }

    private static string DecompressBrotli(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var brotli = new BrotliStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(brotli, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string DecompressGzip(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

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

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
