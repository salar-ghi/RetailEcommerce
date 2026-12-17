using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Application.Common;
using Application.Configuration;
using Presentation.Models;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Infrastructure;
using Infrastructure.Data;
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
using Microsoft.Extensions.Options;
using Moq;
using Presentation.Controllers;
using Presentation.Services;
using SkiaSharp;
using Xunit;

namespace UnitTests;

public class ProductUrlImportAndBulkAttributeTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _webRootDir;
    private readonly ImageHelper _imageHelper;

    public ProductUrlImportAndBulkAttributeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"url_import_tests_{Guid.NewGuid():N}");
        _webRootDir = Path.Combine(_tempDir, "wwwroot");
        Directory.CreateDirectory(_webRootDir);

        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(e => e.ContentRootPath).Returns(_tempDir);
        envMock.Setup(e => e.WebRootPath).Returns(_webRootDir);

        _imageHelper = new ImageHelper(envMock.Object);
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
                // Ignore transient file cleanup locks on Windows
            }
        }
    }

    [Theory]
    [InlineData("http://127.0.0.1/admin")]
    [InlineData("https://127.0.0.53/test")]
    [InlineData("http://localhost/api/secret")]
    [InlineData("http://sub.localhost/test")]
    [InlineData("http://internal-service/health")]
    [InlineData("http://printer.local/status")]
    [InlineData("http://metadata.google.internal/computeMetadata/v1/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://10.0.0.1/private")]
    [InlineData("http://172.16.0.1/private")]
    [InlineData("http://172.31.255.254/private")]
    [InlineData("http://192.168.1.1/router")]
    [InlineData("http://100.64.10.2/cgnat")]
    [InlineData("http://0.0.0.0/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://[::ffff:169.254.169.254]/")]
    [InlineData("http://[64:ff9b::10.0.0.1]/")]
    [InlineData("http://[fc00::1]/")]
    [InlineData("http://[fd12:3456::1]/")]
    [InlineData("http://[fe80::1]/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://digikala.com/file.jpg")]
    [InlineData("https://www.digikala.com:8443/product/dkp-20481188/")]
    [InlineData("https://admin:secret@www.digikala.com/product/dkp-20481188/")]
    public void SafeExternalUrlValidator_BlocksSsrfAndInvalidTargets(string unsafeUrl)
    {
        var ok = SafeExternalUrlValidator.TryValidateUrl(unsafeUrl, out var uri, out var error);

        Assert.False(ok);
        Assert.Null(uri);
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Throws<SsrfValidationException>(() => SafeExternalUrlValidator.ValidateUrl(unsafeUrl));
    }

    [Theory]
    [InlineData("https://www.digikala.com/product/dkp-20481188/?variant_id=73610868")]
    [InlineData("https://dkstatics-public.digikala.com/digikala-products/sample.jpg")]
    [InlineData("https://torob.com/p/f8b1c3d2/%DA%AF%D9%88%D8%B4%DB%8C/")]
    [InlineData("https://basalam.com/store/product/123456")]
    [InlineData("https://www.tecnolife.ir/product-4567/test")]
    public void SafeExternalUrlValidator_AllowsValidPublicUrls(string validUrl)
    {
        var uri = SafeExternalUrlValidator.ValidateUrl(validUrl);

        Assert.NotNull(uri);
        Assert.True(uri.IsAbsoluteUri);
    }

    [Fact]
    public async Task SafeExternalHttpClient_BlocksDnsRebindingToPrivateOrMetadataIp()
    {
        var handlerCalled = false;
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
        {
            handlerCalled = true;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }));

        var safeClient = new SafeExternalHttpClient(
            httpClient,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("169.254.169.254") }));

        await Assert.ThrowsAsync<SsrfValidationException>(() =>
            safeClient.GetAsync(new Uri("https://rebind.attacker.example/product"), 1024 * 1024, "text/html"));

        Assert.False(handlerCalled);
    }

    [Fact]
    public async Task SafeExternalHttpClient_BlocksRedirectToPrivateAddress_AndEnforcesMaxThreeRedirects()
    {
        // Case 1: Public host redirects to AWS metadata IP -> blocked by SSRF check
        using var redirectToPrivateHttp = new HttpClient(new StubHttpMessageHandler((req, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.Found);
            resp.Headers.Location = new Uri("http://169.254.169.254/latest/meta-data/iam");
            return Task.FromResult(resp);
        }));

        var safeClient1 = new SafeExternalHttpClient(
            redirectToPrivateHttp,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));

        await Assert.ThrowsAsync<SsrfValidationException>(() =>
            safeClient1.GetAsync(new Uri("https://public.example.com/item"), 1024 * 1024, "text/html"));

        // Case 2: 4 redirect hops -> rejected (> 3 hops)
        var hopCount = 0;
        using var infiniteRedirectHttp = new HttpClient(new StubHttpMessageHandler((req, _) =>
        {
            hopCount++;
            var resp = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
            resp.Headers.Location = new Uri($"https://public.example.com/hop-{hopCount}");
            return Task.FromResult(resp);
        }));

        var safeClient2 = new SafeExternalHttpClient(
            infiniteRedirectHttp,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            safeClient2.GetAsync(new Uri("https://public.example.com/start"), 1024 * 1024, "text/html"));

        Assert.Equal(4, hopCount);
    }

    [Fact]
    public async Task SafeExternalHttpClient_AbortsStreamingPayloadExceedingMaxResponseBytes()
    {
        var oversizedPayload = new byte[600 * 1024]; // 600 KB
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
        {
            var content = new StreamContent(new MemoryStream(oversizedPayload));
            content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            // Intentionally clear Content-Length to verify streaming byte-limit check
            content.Headers.ContentLength = null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }));

        var safeClient = new SafeExternalHttpClient(
            httpClient,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            safeClient.GetAsync(new Uri("https://public.example.com/large"), maxResponseBytes: 256 * 1024, "text/html"));
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_EnforcesExplicitPermission_NeverBypassesIsAdmin()
    {
        var controller = CreateProductController();
        var importServiceMock = new Mock<IProductUrlImportService>(MockBehavior.Strict);

        // 1. Unauthenticated -> 401
        controller.ControllerContext = BuildControllerContext(authenticated: false);
        var unauthUserService = BuildUserServiceWithPermissions(found: false);
        var unauthRes = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto { Url = "https://www.digikala.com/product/dkp-20481188/" },
            importServiceMock.Object,
            unauthUserService.Object);

        var unauthObj = Assert.IsType<ObjectResult>(unauthRes);
        Assert.Equal(StatusCodes.Status401Unauthorized, unauthObj.StatusCode);

        // 2. Authenticated Admin role + isAdmin=true claim + legacy "all"/"write", WITHOUT catalog.products.write -> 403
        controller.ControllerContext = BuildControllerContext(
            authenticated: true,
            userId: "admin-1",
            isAdminClaim: true,
            roles: new[] { "Admin", "SuperAdmin", "Manager" },
            claimPermissions: new[] { "all", "write", "catalog.products.read" });

        var adminWithoutPermService = BuildUserServiceWithPermissions(
            found: true,
            "all",
            "write",
            PermissionCatalog.CatalogProductsRead);

        var forbiddenRes = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto { Url = "https://www.digikala.com/product/dkp-20481188/" },
            importServiceMock.Object,
            adminWithoutPermService.Object);

        var forbiddenObj = Assert.IsType<ObjectResult>(forbiddenRes);
        Assert.Equal(StatusCodes.Status403Forbidden, forbiddenObj.StatusCode);
        var forbiddenPayload = Assert.IsType<ApiErrorResponse>(forbiddenObj.Value);
        Assert.Contains(PermissionCatalog.CatalogProductsWrite, forbiddenPayload.Message);
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_ProxiesDigikalaApi_AndCachesFor30Minutes()
    {
        var outboundCalls = 0;
        Uri? capturedUri = null;
        const string sampleDigikalaJson = """
            {
              "status": 200,
              "data": {
                "product": {
                  "id": 20481188,
                  "title_fa": "گوشی موبایل سامسونگ مدل Galaxy S24 Ultra"
                }
              }
            }
            """;

        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(It.IsAny<Uri>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Uri uri, int maxBytes, string accept, CancellationToken _) =>
            {
                outboundCalls++;
                capturedUri = uri;
                Assert.Equal(ProductUrlImportService.MaxJsonBytes, maxBytes);
                return new SafeExternalHttpResponse(
                    HttpStatusCode.OK,
                    "application/json",
                    Encoding.UTF8.GetBytes(sampleDigikalaJson),
                    uri);
            });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);

        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        // First call: hits Digikala v2 API and caches under catalog:url-import:{sha256}
        var firstAction = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20481188/%DA%AF%D9%88%D8%B4%DB%8C/?variant_id=73610868"
            },
            importService,
            userService.Object);

        var ok1 = Assert.IsType<OkObjectResult>(firstAction);
        var envelope1 = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(ok1.Value);
        Assert.True(envelope1.Success);
        Assert.NotNull(envelope1.Data);
        Assert.Equal("digikala", envelope1.Data!.Platform);
        Assert.Equal("application/json", envelope1.Data.ContentType);
        Assert.Equal("20481188", envelope1.Data.ExternalProductId);
        Assert.Equal("73610868", envelope1.Data.ExternalVariantId);
        Assert.Equal("https://api.digikala.com/v2/product/20481188/", capturedUri?.ToString());
        Assert.Equal(1, outboundCalls);

        var rawElement = Assert.IsType<JsonElement>(envelope1.Data.RawPayload);
        Assert.Equal(200, rawElement.GetProperty("status").GetInt32());
        Assert.Equal(20481188, rawElement.GetProperty("data").GetProperty("product").GetProperty("id").GetInt32());

        var expectedCacheKey = importService.BuildCacheKey("https://api.digikala.com/v2/product/20481188/");
        Assert.StartsWith("catalog:url-import:", expectedCacheKey);
        Assert.True(memoryCache.TryGetValue(expectedCacheKey, out _));

        // Second call (with a different variant_id query): served from IMemoryCache without hitting HTTP again
        var secondAction = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20481188/?variant_id=99999999",
                Platform = "digikala",
                ExternalProductId = "20481188"
            },
            importService,
            userService.Object);

        var ok2 = Assert.IsType<OkObjectResult>(secondAction);
        var envelope2 = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(ok2.Value);
        Assert.Equal(1, outboundCalls);
        Assert.Equal("99999999", envelope2.Data!.ExternalVariantId);
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_FetchesHtmlForOtherPlatforms_AndRejectsSsrfWith400()
    {
        const string sampleHtml = "<!doctype html><html lang=\"fa\"><head><title>ترب - محصول تستی</title></head><body><h1>گوشی</h1></body></html>";
        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(It.IsAny<Uri>(), ProductUrlImportService.MaxHtmlBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Uri uri, int _, string _, CancellationToken _) => new SafeExternalHttpResponse(
                HttpStatusCode.OK,
                "text/html",
                Encoding.UTF8.GetBytes(sampleHtml),
                uri));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);
        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        var htmlResult = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto { Url = "https://torob.com/p/12345678/sample-phone/" },
            importService,
            userService.Object);

        var ok = Assert.IsType<OkObjectResult>(htmlResult);
        var envelope = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(ok.Value);
        Assert.Equal("torob", envelope.Data!.Platform);
        Assert.Equal("text/html", envelope.Data.ContentType);
        Assert.Equal(sampleHtml, Assert.IsType<string>(envelope.Data.RawPayload));

        // SSRF link -> 400 Bad Request
        var ssrfResult = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto { Url = "http://127.0.0.1/internal" },
            importService,
            userService.Object);

        var badReq = Assert.IsType<BadRequestObjectResult>(ssrfResult);
        var err = Assert.IsType<ApiErrorResponse>(badReq.Value);
        Assert.Equal(StatusCodes.Status400BadRequest, err.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, StatusCodes.Status502BadGateway, ErrorCodes.DependencyFailure, "۴۰۳")]
    [InlineData(HttpStatusCode.Unauthorized, StatusCodes.Status502BadGateway, ErrorCodes.DependencyFailure, "۴۰۱")]
    [InlineData(HttpStatusCode.NotFound, StatusCodes.Status404NotFound, ErrorCodes.NotFound, "۴۰۴")]
    [InlineData(HttpStatusCode.TooManyRequests, StatusCodes.Status429TooManyRequests, ErrorCodes.DependencyFailure, "۴۲۹")]
    public async Task ProductController_ImportFromUrl_MapsUpstreamHttpStatusAccurately(
        HttpStatusCode upstreamStatus,
        int expectedHttpStatus,
        string expectedErrorCode,
        string expectedMessageFragment)
    {
        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(It.IsAny<Uri>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException(
                $"Upstream failed {(int)upstreamStatus}",
                null,
                upstreamStatus));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);
        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        var result = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20481188/test/?variant_id=74886919"
            },
            importService,
            userService.Object);

        var objResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(expectedHttpStatus, objResult.StatusCode);
        var apiError = Assert.IsType<ApiErrorResponse>(objResult.Value);
        Assert.Equal(expectedErrorCode, apiError.ErrorCode);
        Assert.Contains(expectedMessageFragment, apiError.Message);
        Assert.Contains($"UpstreamStatus={(int)upstreamStatus}", apiError.Details);
        Assert.Equal((int)upstreamStatus, apiError.UpstreamStatusCode);
        Assert.True(apiError.CanUseManualFallback);
        Assert.NotNull(apiError.AttemptedStrategies);
        Assert.Contains(ProductUrlImportService.StrategyDigikalaV2Api, apiError.AttemptedStrategies!);
        if (upstreamStatus == HttpStatusCode.NotFound)
        {
            Assert.Equal("api.digikala.com", apiError.UpstreamHost);
            Assert.Single(apiError.AttemptedStrategies!);
        }
        else
        {
            Assert.Equal("www.digikala.com", apiError.UpstreamHost);
            Assert.Contains(ProductUrlImportService.StrategyDigikalaHtml, apiError.AttemptedStrategies!);
        }
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_AcceptsClientSuppliedPayloadFallback_WithoutOutboundHttpCall()
    {
        var mockSafeClient = new Mock<ISafeExternalHttpClient>(MockBehavior.Strict);
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);
        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        using var doc = JsonDocument.Parse("""{"status":200,"data":{"product":{"id":20481188,"title_fa":"iPhone 17 Pro Max"}}}""");
        var jsonAction = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20481188/?product_id=20481188&variant_id=74886919",
                RawPayload = doc.RootElement.Clone()
            },
            importService,
            userService.Object);

        var ok = Assert.IsType<OkObjectResult>(jsonAction);
        var envelope = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(ok.Value);
        Assert.Equal("digikala", envelope.Data!.Platform);
        Assert.Equal("application/json", envelope.Data.ContentType);
        Assert.Equal("20481188", envelope.Data.ExternalProductId);
        Assert.Equal("74886919", envelope.Data.ExternalVariantId);
        var raw = Assert.IsType<JsonElement>(envelope.Data.RawPayload);
        Assert.Equal("iPhone 17 Pro Max", raw.GetProperty("data").GetProperty("product").GetProperty("title_fa").GetString());

        // Subsequent normal call hits cache from fallback import without external HTTP
        var cachedAction = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20481188/?variant_id=999"
            },
            importService,
            userService.Object);

        var okCached = Assert.IsType<OkObjectResult>(cachedAction);
        var cachedEnv = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(okCached.Value);
        Assert.Equal("999", cachedEnv.Data!.ExternalVariantId);

        // Client-supplied RawHtml fallback for another platform
        var htmlAction = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://torob.com/p/555/phone/",
                RawHtml = "<html><title>Torob Phone</title></html>"
            },
            importService,
            userService.Object);

        var okHtml = Assert.IsType<OkObjectResult>(htmlAction);
        var htmlEnv = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(okHtml.Value);
        Assert.Equal("torob", htmlEnv.Data!.Platform);
        Assert.Equal("text/html", htmlEnv.Data.ContentType);
    }

    [Fact]
    public async Task MediaController_UploadFromUrl_ValidatesPermissions_ResizesToWebpWithThumb_AndBlocksSvgOrFakeBytes()
    {
        var largeProductPng = CreateRasterBytes(1800, 1200, SKEncodedImageFormat.Png);
        var largeBrandJpeg = CreateRasterBytes(800, 600, SKEncodedImageFormat.Jpeg);
        var svgBytes = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100\" height=\"100\"></svg>");

        Dictionary<string, string>? capturedProdHeaders = null;
        Dictionary<string, string>? capturedBrandHeaders = null;
        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(
                new Uri("https://dkstatics-public.digikala.com/digikala-products/prod.png"),
                ProductUrlImportService.MaxImageBytes,
                It.IsAny<string>(),
                It.IsAny<Dictionary<string, string>?>(),
                It.IsAny<CancellationToken>()))
            .Callback((Uri _, int _, string _, Dictionary<string, string>? headers, CancellationToken _) => capturedProdHeaders = headers)
            .ReturnsAsync(new SafeExternalHttpResponse(HttpStatusCode.OK, "image/png", largeProductPng, new Uri("https://dkstatics-public.digikala.com/digikala-products/prod.png")));
        mockSafeClient
            .Setup(c => c.GetAsync(
                new Uri("https://dkstatics-public.digikala.com/digikala-brands/logo.jpg"),
                ProductUrlImportService.MaxImageBytes,
                It.IsAny<string>(),
                It.IsAny<Dictionary<string, string>?>(),
                It.IsAny<CancellationToken>()))
            .Callback((Uri _, int _, string _, Dictionary<string, string>? headers, CancellationToken _) => capturedBrandHeaders = headers)
            .ReturnsAsync(new SafeExternalHttpResponse(HttpStatusCode.OK, "image/jpeg", largeBrandJpeg, new Uri("https://dkstatics-public.digikala.com/digikala-brands/logo.jpg")));
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://cdn.example.com/spoofed.png"), ProductUrlImportService.MaxImageBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafeExternalHttpResponse(HttpStatusCode.OK, "image/png", svgBytes, new Uri("https://cdn.example.com/spoofed.png")));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);
        var mediaController = new MediaController(_imageHelper)
        {
            ControllerContext = BuildControllerContext(authenticated: true, userId: "brand-manager")
        };

        // 1. User with ONLY catalog.brands.write cannot upload product gallery media -> 403
        var brandOnlyUserService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogBrandsWrite);
        var deniedProductMedia = await mediaController.UploadFromUrl(
            new UploadMediaFromUrlRequestDto
            {
                ImageUrl = "https://dkstatics-public.digikala.com/digikala-products/prod.png",
                EntityType = "product",
                Folder = "products"
            },
            importService,
            brandOnlyUserService.Object);

        var forbidden = Assert.IsType<ObjectResult>(deniedProductMedia);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);

        // 2. Same user with catalog.brands.write CAN upload brand logo (OSS query stripped + Digikala Referer passed) -> resized <= 400x400 WebP + 300px thumb
        var brandUploadRes = await mediaController.UploadFromUrl(
            new UploadMediaFromUrlRequestDto
            {
                ImageUrl = "https://dkstatics-public.digikala.com/digikala-brands/logo.jpg?x-oss-process=image/resize,m_lfit,h_200,w_200/quality,q_80",
                EntityType = "brand",
                Folder = "brands"
            },
            importService,
            brandOnlyUserService.Object);

        Assert.NotNull(capturedBrandHeaders);
        Assert.Equal("https://www.digikala.com/", capturedBrandHeaders!["Referer"]);

        var brandOk = Assert.IsType<OkObjectResult>(brandUploadRes);
        var brandDto = Assert.IsType<MediaUploadResponseDto>(brandOk.Value);
        Assert.StartsWith("images/brands/", brandDto.Url);
        Assert.EndsWith(".webp", brandDto.Url);
        Assert.NotNull(brandDto.ThumbUrl);
        Assert.EndsWith("_thumb.webp", brandDto.ThumbUrl!);

        using (var brandCodec = SKCodec.Create(Path.Combine(_webRootDir, brandDto.Url)))
        {
            Assert.NotNull(brandCodec);
            Assert.Equal(SKEncodedImageFormat.Webp, brandCodec!.EncodedFormat);
            Assert.Equal(400, brandCodec.Info.Width);
            Assert.Equal(300, brandCodec.Info.Height);
        }

        // 3. User with catalog.products.write uploads 1800x1200 product image (OSS query stripped + Referer passed) -> resized to 1200x800 WebP + 300x200 thumb
        var productUserService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);
        var productUploadRes = await mediaController.UploadFromUrl(
            new UploadMediaFromUrlRequestDto
            {
                ImageUrl = "https://dkstatics-public.digikala.com/digikala-products/prod.png?x-oss-process=image/resize,w_400",
                EntityType = "product",
                Folder = "products"
            },
            importService,
            productUserService.Object);

        Assert.NotNull(capturedProdHeaders);
        Assert.Equal("https://www.digikala.com/", capturedProdHeaders!["Referer"]);

        var prodOk = Assert.IsType<OkObjectResult>(productUploadRes);
        var prodDto = Assert.IsType<MediaUploadResponseDto>(prodOk.Value);
        Assert.StartsWith("images/products/", prodDto.Url);
        Assert.EndsWith(".webp", prodDto.Url);
        Assert.NotNull(prodDto.ThumbUrl);

        using (var prodCodec = SKCodec.Create(Path.Combine(_webRootDir, prodDto.Url)))
        {
            Assert.NotNull(prodCodec);
            Assert.Equal(SKEncodedImageFormat.Webp, prodCodec!.EncodedFormat);
            Assert.Equal(1200, prodCodec!.Info.Width);
            Assert.Equal(800, prodCodec.Info.Height);
        }

        using (var thumbCodec = SKCodec.Create(Path.Combine(_webRootDir, prodDto.ThumbUrl!)))
        {
            Assert.NotNull(thumbCodec);
            Assert.Equal(SKEncodedImageFormat.Webp, thumbCodec!.EncodedFormat);
            Assert.Equal(300, thumbCodec!.Info.Width);
            Assert.Equal(200, thumbCodec.Info.Height);
        }

        // 4. SVG payload spoofed with image/png header -> rejected by magic-byte check with 400 Bad Request
        var spoofedRes = await mediaController.UploadFromUrl(
            new UploadMediaFromUrlRequestDto
            {
                ImageUrl = "https://cdn.example.com/spoofed.png",
                EntityType = "product",
                Folder = "products"
            },
            importService,
            productUserService.Object);

        Assert.IsType<BadRequestObjectResult>(spoofedRes);
    }

    [Fact]
    public void DetectAllowedRemoteImageFormat_RecognizesValidMagicBytes_AndRejectsOtherFormats()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
        byte[] gif = Encoding.ASCII.GetBytes("GIF89a\0\0");
        byte[] webp = Encoding.ASCII.GetBytes("RIFF\x24\x00\x00\x00WEBPVP8 ");
        byte[] avif = [0x00, 0x00, 0x00, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'a', (byte)'v', (byte)'i', (byte)'f', 0, 0, 0, 0];
        byte[] html = Encoding.UTF8.GetBytes("<html><body>Not an image</body></html>");

        Assert.Equal("image/jpeg", ProductUrlImportService.DetectAllowedRemoteImageFormat(jpeg));
        Assert.Equal("image/png", ProductUrlImportService.DetectAllowedRemoteImageFormat(png));
        Assert.Equal("image/gif", ProductUrlImportService.DetectAllowedRemoteImageFormat(gif));
        Assert.Equal("image/webp", ProductUrlImportService.DetectAllowedRemoteImageFormat(webp));
        Assert.Equal("image/avif", ProductUrlImportService.DetectAllowedRemoteImageFormat(avif));
        Assert.Throws<ArgumentException>(() => ProductUrlImportService.DetectAllowedRemoteImageFormat(html));
    }

    [Fact]
    public async Task SafeExternalHttpClient_AttachesDigikalaBrowserHeaders_AndExtraHeaders_AndRetriesTransientFailures()
    {
        var seenHeadersPerHost = new Dictionary<string, HttpRequestHeaders>(StringComparer.OrdinalIgnoreCase);
        var delays = new List<TimeSpan>();
        var apiAttempts = 0;

        using var httpClient = new HttpClient(new StubHttpMessageHandler((req, _) =>
        {
            var host = req.RequestUri!.DnsSafeHost;
            if (host == "api.digikala.com")
            {
                apiAttempts++;
                if (apiAttempts == 1)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                if (apiAttempts == 2)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            }

            seenHeadersPerHost[host] = req.Headers;
            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("""{"ok":true}"""))
            };
            ok.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(ok);
        }));

        var options = Options.Create(new CatalogImportOptions
        {
            TimeoutSeconds = 15,
            RetryCount = 2
        });

        var safeClient = new SafeExternalHttpClient(
            httpClient,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("185.143.234.10") }),
            options: options,
            delayAsync: (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

        // 1. api.digikala.com retries 503 -> 429 -> 200 with exponential backoff and full browser headers
        var apiResponse = await safeClient.GetAsync(
            new Uri("https://api.digikala.com/v2/product/20672612/"),
            ProductUrlImportService.MaxJsonBytes,
            "application/json");

        Assert.Equal(HttpStatusCode.OK, apiResponse.StatusCode);
        Assert.Equal(3, apiAttempts);
        Assert.Equal(2, delays.Count);
        Assert.True(delays[1] > delays[0], "Exponential backoff should increase retry delay.");

        foreach (var target in new[]
        {
            "https://www.digikala.com/product/dkp-20672612/",
            "https://dkstatics-public.digikala.com/digikala-products/sample.jpg"
        })
        {
            await safeClient.GetAsync(
                new Uri(target),
                ProductUrlImportService.MaxHtmlBytes,
                "*/*",
                new Dictionary<string, string> { ["X-Custom-Probe"] = "1" });
        }

        foreach (var dkHost in new[] { "api.digikala.com", "www.digikala.com", "dkstatics-public.digikala.com" })
        {
            Assert.True(seenHeadersPerHost.TryGetValue(dkHost, out var headers));
            Assert.Equal("https://www.digikala.com", headers!.GetValues("Origin").Single());
            Assert.Equal("https://www.digikala.com/", headers.GetValues("Referer").Single());
            Assert.Equal("same-site", headers.GetValues("Sec-Fetch-Site").Single());
            Assert.Equal("cors", headers.GetValues("Sec-Fetch-Mode").Single());
            Assert.Equal("empty", headers.GetValues("Sec-Fetch-Dest").Single());
            Assert.True(headers.Contains("sec-ch-ua"));
            Assert.Equal("?0", headers.GetValues("sec-ch-ua-mobile").Single());
            Assert.Equal("\"Windows\"", headers.GetValues("sec-ch-ua-platform").Single());
            Assert.Equal("desktop", headers.GetValues("x-web-client").Single());
        }

        Assert.Equal("1", seenHeadersPerHost["www.digikala.com"].GetValues("X-Custom-Probe").Single());

        // Non-Digikala host must NOT get Digikala-specific Origin/x-web-client headers
        await safeClient.GetAsync(new Uri("https://torob.com/p/123/test/"), ProductUrlImportService.MaxHtmlBytes, "text/html");
        Assert.False(seenHeadersPerHost["torob.com"].Contains("x-web-client"));
        Assert.False(seenHeadersPerHost["torob.com"].Contains("Origin"));
    }

    [Fact]
    public async Task SafeExternalHttpClient_RetriesOnTimeouts_AndDoesNotRetry403()
    {
        var timeoutCalls = 0;
        var forbiddenCalls = 0;
        var delays = new List<TimeSpan>();

        using var httpClient = new HttpClient(new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath.Contains("timeout", StringComparison.Ordinal))
            {
                timeoutCalls++;
                if (timeoutCalls < 3)
                    throw new TaskCanceledException("Simulated HTTP timeout", new TimeoutException());
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("{}"))
                });
            }

            forbiddenCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        }));

        var safeClient = new SafeExternalHttpClient(
            httpClient,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }),
            options: Options.Create(new CatalogImportOptions { RetryCount = 2 }),
            delayAsync: (d, _) =>
            {
                delays.Add(d);
                return Task.CompletedTask;
            });

        var res = await safeClient.GetAsync(new Uri("https://public.example.com/timeout-test"), 1024, "application/json");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(3, timeoutCalls);
        Assert.Equal(2, delays.Count);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            safeClient.GetAsync(new Uri("https://public.example.com/blocked"), 1024, "application/json"));
        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
        Assert.Equal(1, forbiddenCalls);
    }

    [Fact]
    public async Task SafeExternalHttpClient_ProxyMode_ConfiguresWebProxy_AndPreservesSsrfValidation()
    {
        var proxyOptions = new CatalogImportOptions
        {
            ProxyUrl = "socks5://185.55.225.10:1080",
            ProxyUsername = "ir-user",
            ProxyPassword = "ir-password",
            TimeoutSeconds = 20,
            RetryCount = 1
        };

        using var proxiedHandler = SafeExternalHttpClient.CreateSocketsHttpHandler(proxyOptions);
        Assert.True(proxiedHandler.UseProxy);
        Assert.NotNull(proxiedHandler.Proxy);
        Assert.Null(proxiedHandler.ConnectCallback);
        var webProxy = Assert.IsType<WebProxy>(proxiedHandler.Proxy);
        Assert.Equal("socks5://185.55.225.10:1080/", webProxy.Address!.AbsoluteUri);
        var creds = Assert.IsType<NetworkCredential>(webProxy.Credentials);
        Assert.Equal("ir-user", creds.UserName);
        Assert.Equal("ir-password", creds.Password);

        using var directHandler = SafeExternalHttpClient.CreateSocketsHttpHandler(new CatalogImportOptions());
        Assert.False(directHandler.UseProxy);
        Assert.Null(directHandler.Proxy);
        Assert.NotNull(directHandler.ConnectCallback);

        // Even with ProxyUrl enabled, SSRF targets & redirects to private/metadata IPs MUST still be blocked before sending
        var handlerCalled = false;
        using var stubClient = new HttpClient(new StubHttpMessageHandler((req, _) =>
        {
            handlerCalled = true;
            if (req.RequestUri!.AbsolutePath.Contains("redir", StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("http://192.168.10.1/admin");
                return Task.FromResult(redirect);
            }

            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("""{"status":200}"""))
            };
            ok.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(ok);
        }));

        // Simulate local DNS failure (e.g. isolated server deferring DNS resolution to Iran proxy)
        var proxiedSafeClient = new SafeExternalHttpClient(
            stubClient,
            dnsResolver: (_, _) => throw new SocketException((int)SocketError.HostNotFound),
            options: Options.Create(proxyOptions));

        await Assert.ThrowsAsync<SsrfValidationException>(() =>
            proxiedSafeClient.GetAsync(new Uri("http://169.254.169.254/latest/meta-data/"), 1024, "application/json"));
        await Assert.ThrowsAsync<SsrfValidationException>(() =>
            proxiedSafeClient.GetAsync(new Uri("http://127.0.0.1/secret"), 1024, "application/json"));
        Assert.False(handlerCalled);

        // Public target redirects to RFC1918 private IP -> blocked
        await Assert.ThrowsAsync<SsrfValidationException>(() =>
            proxiedSafeClient.GetAsync(new Uri("https://www.digikala.com/redir"), 1024, "text/html"));
        Assert.True(handlerCalled);

        // Public target succeeds even when local DNS fails (proxy resolves remotely)
        var publicRes = await proxiedSafeClient.GetAsync(
            new Uri("https://api.digikala.com/v2/product/20672612/"),
            1024,
            "application/json");
        Assert.Equal(HttpStatusCode.OK, publicRes.StatusCode);

        // If local DNS resolves to a private/metadata IP while proxy is enabled -> still blocked
        var rebindProxiedClient = new SafeExternalHttpClient(
            stubClient,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("10.0.0.5") }),
            options: Options.Create(proxyOptions));
        await Assert.ThrowsAsync<SsrfValidationException>(() =>
            rebindProxiedClient.GetAsync(new Uri("https://rebind.attacker.example/item"), 1024, "application/json"));
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_Strategy1_ExtractsFullDigikalaProduct_Dkp20672612_AndVariant83017022()
    {
        var fullDigikalaJson = BuildFullDigikalaV2SampleJson();
        Uri? capturedApiUri = null;

        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(It.IsAny<Uri>(), ProductUrlImportService.MaxJsonBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Uri uri, int _, string _, CancellationToken _) =>
            {
                capturedApiUri = uri;
                return new SafeExternalHttpResponse(
                    HttpStatusCode.OK,
                    "application/json",
                    Encoding.UTF8.GetBytes(fullDigikalaJson),
                    uri);
            });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);
        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "catalog-editor");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        var actionResult = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20672612/smartphone-flagship/?product_id=20672612&variant_id=83017022"
            },
            importService,
            userService.Object);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var envelope = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(ok.Value);
        var dto = envelope.Data!;

        Assert.Equal("digikala", dto.Platform);
        Assert.Equal("application/json", dto.ContentType);
        Assert.Equal("20672612", dto.ExternalProductId);
        Assert.Equal("83017022", dto.ExternalVariantId);
        Assert.Equal(ProductUrlImportService.StrategyDigikalaV2Api, dto.FetchStrategy);
        Assert.Equal("https://api.digikala.com/v2/product/20672612/", capturedApiUri?.ToString());

        var normalized = dto.NormalizedProduct;
        Assert.NotNull(normalized);
        Assert.Equal("20672612", normalized!.ExternalProductId);
        Assert.Equal("83017022", normalized.SelectedVariantId);
        Assert.Equal("گوشی موبایل سامسونگ مدل Galaxy S25 Ultra ظرفیت 512 گیگابایت", normalized.TitleFa);
        Assert.Equal("Samsung Galaxy S25 Ultra 512GB", normalized.TitleEn);

        // Brand + cleaned logo
        Assert.NotNull(normalized.Brand);
        Assert.Equal("سامسونگ", normalized.Brand!.TitleFa);
        Assert.Equal("Samsung", normalized.Brand.TitleEn);
        Assert.Equal("https://dkstatics-public.digikala.com/digikala-brands/samsung.png", normalized.Brand.LogoUrl);

        // Category + Breadcrumbs
        Assert.NotNull(normalized.Category);
        Assert.Equal("گوشی موبایل", normalized.Category!.TitleFa);
        Assert.Equal(3, normalized.Breadcrumbs.Count);
        Assert.Equal("کالای دیجیتال", normalized.Breadcrumbs[0].Title);

        // All variants + prices + matched variant 83017022
        Assert.Equal(2, normalized.Variants.Count);
        Assert.NotNull(normalized.SelectedVariant);
        Assert.Equal("83017022", normalized.SelectedVariant!.Id);
        Assert.True(normalized.SelectedVariant.IsSelected);
        Assert.Equal("مشکی تیتانیوم", normalized.SelectedVariant.ColorTitle);
        Assert.Equal("#1F1F1F", normalized.SelectedVariant.ColorHex);
        Assert.Equal(845000000m, normalized.SelectedVariant.SellingPrice);
        Assert.Equal(890000000m, normalized.SelectedVariant.RrpPrice);
        Assert.Equal(5, normalized.SelectedVariant.DiscountPercent);

        // Specifications
        Assert.Equal(2, normalized.Specifications.Count);
        Assert.Contains(normalized.Specifications, g => g.Title == "مشخصات فیزیکی");

        // Full description + Expert reviews + review images
        Assert.Contains("پرچمدار سامسونگ", normalized.Description);
        Assert.NotNull(normalized.ExpertReviews);
        Assert.Equal("بررسی تخصصی کوتاه", normalized.ExpertReviews!.ShortReview);
        Assert.Contains("صفحه‌نمایش فوق‌العاده", normalized.ExpertReviews.Advantages);
        Assert.Contains("قیمت بالا", normalized.ExpertReviews.Disadvantages);
        Assert.Equal(2, normalized.ExpertReviews.Sections.Count);
        Assert.Single(normalized.ReviewImageUrls);
        Assert.Equal("https://dkstatics-public.digikala.com/digikala-review/s25-camera.jpg", normalized.ReviewImageUrls[0]);

        // Dimensions parsed from Persian digits
        Assert.NotNull(normalized.Dimensions);
        Assert.Equal(162.8m, normalized.Dimensions!.Length);
        Assert.Equal(77.6m, normalized.Dimensions.Width);
        Assert.Equal(8.2m, normalized.Dimensions.Height);
        Assert.Equal(218m, normalized.Dimensions.Weight);
        Assert.Equal("mm", normalized.Dimensions.DimensionUnit);
        Assert.Equal("g", normalized.Dimensions.WeightUnit);

        // Gallery images cleaned without x-oss-process
        Assert.Equal("https://dkstatics-public.digikala.com/digikala-products/main-s25.jpg", normalized.MainImageUrl);
        Assert.Equal(3, normalized.GalleryImages.Count);
        Assert.All(normalized.GalleryImages, url => Assert.DoesNotContain("x-oss-process", url));
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_Strategy1Forbidden_FallsBackToStrategy2NextData_AndJsonLd()
    {
        var fullDigikalaJson = BuildFullDigikalaV2SampleJson();
        using var productDoc = JsonDocument.Parse(fullDigikalaJson);
        var productRaw = productDoc.RootElement.GetProperty("data").GetProperty("product").GetRawText();

        var nextDataHtml = $$"""
            <!doctype html>
            <html lang="fa">
            <head><title>Digikala</title></head>
            <body>
            <script id="__NEXT_DATA__" type="application/json">
            {
              "props": {
                "pageProps": {
                  "dehydratedState": {
                    "queries": [
                      {
                        "state": {
                          "data": {
                            "product": {{productRaw}}
                          }
                        }
                      }
                    ]
                  }
                }
              }
            }
            </script>
            </body>
            </html>
            """;

        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://api.digikala.com/v2/product/20672612/"), ProductUrlImportService.MaxJsonBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden));
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://www.digikala.com/product/dkp-20672612/"), ProductUrlImportService.MaxHtmlBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafeExternalHttpResponse(
                HttpStatusCode.OK,
                "text/html",
                Encoding.UTF8.GetBytes(nextDataHtml),
                new Uri("https://www.digikala.com/product/dkp-20672612/")));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);
        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        var actionRes = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20672612/slug/?product_id=20672612&variant_id=83017022"
            },
            importService,
            userService.Object);

        var ok = Assert.IsType<OkObjectResult>(actionRes);
        var envelope = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(ok.Value);
        Assert.Equal(ProductUrlImportService.StrategyDigikalaHtmlNextData, envelope.Data!.FetchStrategy);
        Assert.Equal("application/json", envelope.Data.ContentType);
        Assert.Equal("20672612", envelope.Data.ExternalProductId);
        Assert.Equal("83017022", envelope.Data.ExternalVariantId);
        Assert.NotNull(envelope.Data.NormalizedProduct);
        Assert.Equal("83017022", envelope.Data.NormalizedProduct!.SelectedVariant!.Id);
        Assert.Equal(3, envelope.Data.NormalizedProduct.GalleryImages.Count);

        // Also test JSON-LD fallback when Strategy 1 returns HTTP 200 challenge without data.product and HTML only contains ld+json
        const string jsonLdHtml = """
            <!doctype html>
            <html>
            <head>
              <script type="application/ld+json">
              {
                "@context": "https://schema.org",
                "@type": "BreadcrumbList",
                "itemListElement": [
                  { "@type": "ListItem", "position": 1, "name": "کالای دیجیتال", "item": "/main/electronic-devices/" },
                  { "@type": "ListItem", "position": 2, "name": "گوشی موبایل", "item": "/search/category-mobile-phone/" }
                ]
              }
              </script>
              <script type="application/ld+json">
              {
                "@context": "https://schema.org",
                "@type": "Product",
                "sku": "20672612",
                "name": "گوشی سامسونگ S25",
                "alternateName": "Samsung S25",
                "description": "توضیحات کامل محصول از JSON-LD",
                "brand": { "@type": "Brand", "name": "Samsung", "logo": "https://dkstatics-public.digikala.com/brand.png?x-oss-process=resize,w_100" },
                "image": ["https://dkstatics-public.digikala.com/img1.jpg?x-oss-process=resize,w_600"],
                "offers": {
                  "@type": "Offer",
                  "sku": "83017022",
                  "price": 750000000,
                  "priceCurrency": "IRR",
                  "availability": "https://schema.org/InStock"
                }
              }
              </script>
            </head>
            <body></body>
            </html>
            """;

        var mockJsonLdClient = new Mock<ISafeExternalHttpClient>();
        mockJsonLdClient
            .Setup(c => c.GetAsync(new Uri("https://api.digikala.com/v2/product/99900011/"), ProductUrlImportService.MaxJsonBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafeExternalHttpResponse(HttpStatusCode.OK, "text/html", Encoding.UTF8.GetBytes("<html>Challenge</html>"), new Uri("https://api.digikala.com/v2/product/99900011/")));
        mockJsonLdClient
            .Setup(c => c.GetAsync(new Uri("https://www.digikala.com/product/dkp-99900011/"), ProductUrlImportService.MaxHtmlBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafeExternalHttpResponse(HttpStatusCode.OK, "text/html", Encoding.UTF8.GetBytes(jsonLdHtml), new Uri("https://www.digikala.com/product/dkp-99900011/")));

        var jsonLdService = new ProductUrlImportService(mockJsonLdClient.Object, _imageHelper, memoryCache);
        var jsonLdRes = await jsonLdService.ImportFromUrlAsync(new ImportProductFromUrlRequestDto
        {
            Url = "https://www.digikala.com/product/dkp-99900011/?variant_id=83017022"
        });

        Assert.Equal(ProductUrlImportService.StrategyDigikalaHtmlJsonLd, jsonLdRes.FetchStrategy);
        Assert.Equal("application/json", jsonLdRes.ContentType);
        Assert.NotNull(jsonLdRes.NormalizedProduct);
        Assert.Equal("گوشی سامسونگ S25", jsonLdRes.NormalizedProduct!.TitleFa);
        Assert.Equal("https://dkstatics-public.digikala.com/brand.png", jsonLdRes.NormalizedProduct.Brand!.LogoUrl);
        Assert.Equal("83017022", jsonLdRes.NormalizedProduct.SelectedVariant!.Id);
        Assert.Equal(750000000m, jsonLdRes.NormalizedProduct.SelectedVariant.SellingPrice);
        Assert.Equal(2, jsonLdRes.NormalizedProduct.Breadcrumbs.Count);
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_Strategy3WorkerFallback_ForwardsPayloadAndApiKey_AndAcceptsRawOrNormalizedJson()
    {
        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(It.IsAny<Uri>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Blocked by WAF", null, HttpStatusCode.Forbidden));

        string? capturedWorkerBody = null;
        string? capturedApiKey = null;
        var workerShouldReturnNormalized = false;

        using var workerClient = new HttpClient(new StubHttpMessageHandler(async (req, ct) =>
        {
            Assert.Equal(HttpMethod.Post, req.Method);
            Assert.Equal("https://ir-scraper.example.com/scrape", req.RequestUri!.AbsoluteUri);
            capturedApiKey = req.Headers.TryGetValues("X-API-Key", out var keys) ? keys.Single() : null;
            capturedWorkerBody = await req.Content!.ReadAsStringAsync(ct);

            var responseBody = workerShouldReturnNormalized
                ? """
                  {
                    "externalProductId": "20672612",
                    "titleFa": "محصول نرمال‌شده از ورکر",
                    "titleEn": "Worker Normalized Product",
                    "brand": { "name": "Apple", "logoUrl": "https://dkstatics-public.digikala.com/apple.png?x-oss-process=resize,w_200" },
                    "category": { "titleFa": "گوشی موبایل" },
                    "variants": [
                      { "id": "83017022", "colorTitle": "سفید", "sellingPrice": 910000000, "rrpPrice": 950000000 }
                    ],
                    "galleryImages": ["https://dkstatics-public.digikala.com/w1.jpg?x-oss-process=resize,w_800"]
                  }
                  """
                : BuildFullDigikalaV2SampleJson();

            var msg = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(responseBody))
            };
            msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return msg;
        }));

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(ProductUrlImportService.ScraperWorkerHttpClientName)).Returns(workerClient);

        var options = Options.Create(new CatalogImportOptions
        {
            ScraperWorkerUrl = "https://ir-scraper.example.com/scrape",
            ScraperWorkerApiKey = "worker-secret-123",
            TimeoutSeconds = 15
        });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(
            mockSafeClient.Object,
            _imageHelper,
            memoryCache,
            logger: null,
            options: options,
            httpClientFactory: factoryMock.Object);

        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        // Case 1: Worker returns raw Digikala v2 JSON
        var rawWorkerRes = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20672612/test/?product_id=20672612&variant_id=83017022"
            },
            importService,
            userService.Object);

        var ok1 = Assert.IsType<OkObjectResult>(rawWorkerRes);
        var env1 = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(ok1.Value);
        Assert.Equal(ProductUrlImportService.StrategyScraperWorker, env1.Data!.FetchStrategy);
        Assert.Equal("worker-secret-123", capturedApiKey);
        Assert.NotNull(capturedWorkerBody);
        using (var sentDoc = JsonDocument.Parse(capturedWorkerBody!))
        {
            Assert.Equal("digikala", sentDoc.RootElement.GetProperty("platform").GetString());
            Assert.Equal("20672612", sentDoc.RootElement.GetProperty("externalProductId").GetString());
            Assert.Equal("83017022", sentDoc.RootElement.GetProperty("externalVariantId").GetString());
        }
        Assert.Equal("83017022", env1.Data.NormalizedProduct!.SelectedVariant!.Id);

        // Case 2: Worker returns normalized JSON (different product ID so cache isn't hit)
        workerShouldReturnNormalized = true;
        var normWorkerRes = await importService.ImportFromUrlAsync(new ImportProductFromUrlRequestDto
        {
            Url = "https://www.digikala.com/product/dkp-20672699/test/?variant_id=83017022"
        });

        Assert.Equal(ProductUrlImportService.StrategyScraperWorker, normWorkerRes.FetchStrategy);
        Assert.Equal("محصول نرمال‌شده از ورکر", normWorkerRes.NormalizedProduct!.TitleFa);
        Assert.Equal("https://dkstatics-public.digikala.com/apple.png", normWorkerRes.NormalizedProduct.Brand!.LogoUrl);
        Assert.Equal("https://dkstatics-public.digikala.com/w1.jpg", normWorkerRes.NormalizedProduct.GalleryImages[0]);
        Assert.Equal("83017022", normWorkerRes.NormalizedProduct.SelectedVariant!.Id);
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_ReturnsStructuredErrorDiagnostics_WhenAllThreeStrategiesFail()
    {
        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(It.IsAny<Uri>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Blocked", null, HttpStatusCode.Forbidden));

        using var failingWorkerClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway))));

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(ProductUrlImportService.ScraperWorkerHttpClientName)).Returns(failingWorkerClient);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(
            mockSafeClient.Object,
            _imageHelper,
            memoryCache,
            options: Options.Create(new CatalogImportOptions { ScraperWorkerUrl = "https://worker.example.com/scrape" }),
            httpClientFactory: factoryMock.Object);

        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        var actionRes = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20672612/test/?variant_id=83017022"
            },
            importService,
            userService.Object);

        var obj = Assert.IsType<ObjectResult>(actionRes);
        Assert.Equal(StatusCodes.Status502BadGateway, obj.StatusCode);
        var err = Assert.IsType<ApiErrorResponse>(obj.Value);
        Assert.Equal("worker.example.com", err.UpstreamHost);
        Assert.Equal(502, err.UpstreamStatusCode);
        Assert.True(err.CanUseManualFallback);
        Assert.Equal(
            new[]
            {
                ProductUrlImportService.StrategyDigikalaV2Api,
                ProductUrlImportService.StrategyDigikalaHtml,
                ProductUrlImportService.StrategyScraperWorker
            },
            err.AttemptedStrategies);
    }

    [Fact]
    public async Task MediaController_UploadBatchFromUrls_EnforcesMax4Concurrency_StripsOss_PassesReferer_AndHandlesPartialFailures()
    {
        var pngBytes = CreateRasterBytes(600, 600, SKEncodedImageFormat.Png);
        var activeDownloads = 0;
        var maxObservedConcurrency = 0;
        var gate = new object();
        var seenUrls = new List<string>();

        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(
                It.IsAny<Uri>(),
                ProductUrlImportService.MaxImageBytes,
                It.IsAny<string>(),
                It.IsAny<Dictionary<string, string>?>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (Uri uri, int _, string _, Dictionary<string, string>? headers, CancellationToken _) =>
            {
                Assert.NotNull(headers);
                Assert.Equal("https://www.digikala.com/", headers!["Referer"]);
                Assert.DoesNotContain("x-oss-process", uri.AbsoluteUri);

                var current = Interlocked.Increment(ref activeDownloads);
                lock (gate)
                {
                    seenUrls.Add(uri.AbsoluteUri);
                    if (current > maxObservedConcurrency)
                        maxObservedConcurrency = current;
                }

                await Task.Delay(35);
                Interlocked.Decrement(ref activeDownloads);

                if (uri.AbsoluteUri.Contains("missing.jpg", StringComparison.Ordinal))
                    throw new HttpRequestException("Not Found", null, HttpStatusCode.NotFound);

                return new SafeExternalHttpResponse(HttpStatusCode.OK, "image/png", pngBytes, uri);
            });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);
        var mediaController = new MediaController(_imageHelper)
        {
            ControllerContext = BuildControllerContext(authenticated: true, userId: "catalog-editor")
        };
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        var batchRequest = new UploadMediaBatchFromUrlsRequestDto
        {
            EntityType = "product",
            Folder = "products",
            ImageUrls = new List<string>
            {
                "https://dkstatics-public.digikala.com/digikala-products/1.png?x-oss-process=image/resize,w_800",
                "https://dkstatics-public.digikala.com/digikala-products/2.png?x-oss-process=image/resize,w_800",
                "https://dkstatics-public.digikala.com/digikala-products/3.png?x-oss-process=image/resize,w_800",
                "https://dkstatics-public.digikala.com/digikala-products/4.png?x-oss-process=image/resize,w_800",
                "https://dkstatics-public.digikala.com/digikala-products/5.png?x-oss-process=image/resize,w_800",
                "https://dkstatics-public.digikala.com/digikala-products/6.png?x-oss-process=image/resize,w_800",
                "https://dkstatics-public.digikala.com/digikala-products/missing.jpg",
                "http://127.0.0.1/ssrf.png"
            }
        };

        var actionResult = await mediaController.UploadBatchFromUrls(
            batchRequest,
            importService,
            userService.Object);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        var response = Assert.IsType<UploadMediaBatchFromUrlsResponseDto>(ok.Value);

        Assert.Equal(8, response.TotalCount);
        Assert.Equal(6, response.SucceededCount);
        Assert.Equal(2, response.FailedCount);
        Assert.InRange(maxObservedConcurrency, 1, ProductUrlImportService.MaxBatchImageConcurrency);
        Assert.All(response.Items.Take(6), item =>
        {
            Assert.True(item.Success);
            Assert.StartsWith("images/products/", item.Url!);
            Assert.EndsWith(".webp", item.Url!);
            Assert.NotNull(item.ThumbUrl);
            Assert.DoesNotContain("x-oss-process", item.CleanedUrl);
        });
        Assert.False(response.Items[6].Success);
        Assert.False(response.Items[7].Success);
    }

    [Fact]
    public void CatalogImportOptions_BindsConfigurationSection_AndRegistersDependencies()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Server=.;Database=Test;Trusted_Connection=True;",
                ["ConnectionStrings:RedisConnection"] = "localhost:6379",
                ["CatalogImport:ProxyUrl"] = "http://iran-proxy.example.com:3128",
                ["CatalogImport:ProxyUsername"] = "proxyuser",
                ["CatalogImport:ProxyPassword"] = "proxypass",
                ["CatalogImport:ScraperWorkerUrl"] = "https://worker.example.com/scrape",
                ["CatalogImport:ScraperWorkerApiKey"] = "key-999",
                ["CatalogImport:TimeoutSeconds"] = "22",
                ["CatalogImport:RetryCount"] = "3"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddApplicationServices(config);
        using var provider = services.BuildServiceProvider();

        var bound = provider.GetRequiredService<IOptions<CatalogImportOptions>>().Value;
        Assert.Equal("http://iran-proxy.example.com:3128", bound.ProxyUrl);
        Assert.Equal("proxyuser", bound.ProxyUsername);
        Assert.Equal("proxypass", bound.ProxyPassword);
        Assert.Equal("https://worker.example.com/scrape", bound.ScraperWorkerUrl);
        Assert.Equal("key-999", bound.ScraperWorkerApiKey);
        Assert.Equal(22, bound.TimeoutSeconds);
        Assert.Equal(3, bound.RetryCount);
    }

    private static string BuildFullDigikalaV2SampleJson() => """
        {
          "status": 200,
          "data": {
            "product": {
              "id": 20672612,
              "title_fa": "گوشی موبایل سامسونگ مدل Galaxy S25 Ultra ظرفیت 512 گیگابایت",
              "title_en": "Samsung Galaxy S25 Ultra 512GB",
              "brand": {
                "id": 18,
                "code": "samsung",
                "title_fa": "سامسونگ",
                "title_en": "Samsung",
                "logo": {
                  "url": ["https://dkstatics-public.digikala.com/digikala-brands/samsung.png?x-oss-process=image/resize,m_lfit,h_200,w_200"]
                }
              },
              "category": {
                "id": 11,
                "code": "mobile-phone",
                "title_fa": "گوشی موبایل",
                "title_en": "Mobile Phone"
              },
              "breadcrumb": [
                { "title": "کالای دیجیتال", "url": { "uri": "/main/electronic-devices/" } },
                { "title": "موبایل", "url": { "uri": "/main/mobile/" } },
                { "title": "گوشی موبایل", "url": { "uri": "/search/category-mobile-phone/" } }
              ],
              "images": {
                "main": {
                  "url": ["https://dkstatics-public.digikala.com/digikala-products/main-s25.jpg?x-oss-process=image/resize,m_lfit,h_800,w_800/quality,q_90"]
                },
                "list": [
                  { "url": ["https://dkstatics-public.digikala.com/digikala-products/gal-1.jpg?x-oss-process=image/resize,w_800"] },
                  { "url": ["https://dkstatics-public.digikala.com/digikala-products/gal-2.jpg?x-oss-process=image/resize,w_800"] }
                ]
              },
              "default_variant": {
                "id": 83017021,
                "color": { "id": 1, "title": "نقره‌ای", "hex_code": "#C0C0C0" },
                "warranty": { "id": 10, "title_fa": "گارانتی ۱۸ ماهه" },
                "seller": { "id": 1, "title": "دیجی‌کالا" },
                "status": "marketable",
                "price": { "selling_price": 860000000, "rrp_price": 890000000, "discount_percent": 3 }
              },
              "variants": [
                {
                  "id": 83017021,
                  "color": { "id": 1, "title": "نقره‌ای", "hex_code": "#C0C0C0" },
                  "warranty": { "id": 10, "title_fa": "گارانتی ۱۸ ماهه" },
                  "seller": { "id": 1, "title": "دیجی‌کالا" },
                  "status": "marketable",
                  "price": { "selling_price": 860000000, "rrp_price": 890000000, "discount_percent": 3 }
                },
                {
                  "id": 83017022,
                  "color": { "id": 2, "title": "مشکی تیتانیوم", "hex_code": "#1F1F1F" },
                  "warranty": { "id": 11, "title_fa": "گارانتی ۲۴ ماهه شرکتی" },
                  "seller": { "id": 2, "title": "فروشنده برگزیده" },
                  "status": "marketable",
                  "price": { "selling_price": 845000000, "rrp_price": 890000000, "discount_percent": 5 }
                }
              ],
              "specifications": [
                {
                  "title": "مشخصات فیزیکی",
                  "attributes": [
                    { "title": "ابعاد", "values": ["۱۶۲.۸ × ۷۷.۶ × ۸.۲ میلی‌متر"] },
                    { "title": "وزن", "values": ["۲۱۸ گرم"] }
                  ]
                },
                {
                  "title": "نمایشگر",
                  "attributes": [
                    { "title": "اندازه", "values": ["۶.۹ اینچ"] }
                  ]
                }
              ],
              "review": {
                "description": "<p>پرچمدار سامسونگ با پردازنده نسل جدید و دوربین ۲۰۰ مگاپیکسلی</p>"
              },
              "expert_reviews": {
                "short_review": "بررسی تخصصی کوتاه",
                "technical_properties": {
                  "advantages": ["صفحه‌نمایش فوق‌العاده", "قلم S Pen"],
                  "disadvantages": ["قیمت بالا"]
                },
                "review_sections": [
                  {
                    "title": "طراحی و نمایشگر",
                    "sections": [
                      { "template": "text", "text": "بدنه تیتانیومی بسیار مقاوم است." },
                      { "template": "image", "text": "", "image": "https://dkstatics-public.digikala.com/digikala-review/s25-camera.jpg?x-oss-process=image/resize,w_1200" }
                    ]
                  }
                ]
              }
            }
          }
        }
        """;

    [Fact]
    public async Task ProductController_ImportFromUrl_MapsUpstreamTimeoutsTo504WithDiagnostics()
    {
        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(It.IsAny<Uri>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("Simulated timeout", new TimeoutException()));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);
        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        var actionRes = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20672612/test/?variant_id=83017022"
            },
            importService,
            userService.Object);

        var obj = Assert.IsType<ObjectResult>(actionRes);
        Assert.Equal(StatusCodes.Status504GatewayTimeout, obj.StatusCode);
        var err = Assert.IsType<ApiErrorResponse>(obj.Value);
        Assert.Equal(ErrorCodes.DependencyFailure, err.ErrorCode);
        Assert.Equal("www.digikala.com", err.UpstreamHost);
        Assert.Equal(504, err.UpstreamStatusCode);
        Assert.True(err.CanUseManualFallback);
        Assert.Equal(
            new[]
            {
                ProductUrlImportService.StrategyDigikalaV2Api,
                ProductUrlImportService.StrategyDigikalaHtml
            },
            err.AttemptedStrategies);
    }

    [Fact]
    public async Task ProductUrlImportService_ExtractsDigikalaProductFromNextJsAppRouterFlightChunks()
    {
        var fullDigikalaJson = BuildFullDigikalaV2SampleJson();
        using var productDoc = JsonDocument.Parse(fullDigikalaJson);
        var dataRaw = productDoc.RootElement.GetProperty("data").GetRawText();

        // Next.js App Router streams React Server Components payload inside self.__next_f.push([1, "..."])
        var rawFlightPayload = $"1a:[\"$\",\"$L12\",null,{dataRaw}]\n";
        var half = rawFlightPayload.Length / 2;
        var chunk1 = JsonSerializer.Serialize(rawFlightPayload[..half]);
        var chunk2 = JsonSerializer.Serialize(rawFlightPayload[half..]);
        var nextFlightHtml = $$"""
            <!doctype html>
            <html lang="fa">
            <head><title>خرید و قیمت گوشی | دیجی‌کالا</title></head>
            <body>
            <script>self.__next_f.push([1,{{chunk1}}])</script>
            <script>self.__next_f.push([1,{{chunk2}}])</script>
            </body>
            </html>
            """;

        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://api.digikala.com/v2/product/20672612/"), ProductUrlImportService.MaxJsonBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden));
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://www.digikala.com/product/dkp-20672612/"), ProductUrlImportService.MaxHtmlBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafeExternalHttpResponse(
                HttpStatusCode.OK,
                "text/html",
                Encoding.UTF8.GetBytes(nextFlightHtml),
                new Uri("https://www.digikala.com/product/dkp-20672612/")));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(mockSafeClient.Object, _imageHelper, memoryCache);

        var res = await importService.ImportFromUrlAsync(new ImportProductFromUrlRequestDto
        {
            Url = "https://www.digikala.com/product/dkp-20672612/slug/?variant_id=83017022"
        });

        Assert.Equal(ProductUrlImportService.StrategyDigikalaHtmlNextFlight, res.FetchStrategy);
        Assert.Equal("application/json", res.ContentType);
        Assert.NotNull(res.NormalizedProduct);
        Assert.Equal("20672612", res.NormalizedProduct!.ExternalProductId);
        Assert.Equal("83017022", res.NormalizedProduct.SelectedVariant!.Id);
        Assert.Equal(3, res.NormalizedProduct.GalleryImages.Count);
    }

    [Fact]
    public async Task ProductController_ImportFromUrl_FallsBackToHeadlessBrowserCdp_WhenApiAndHtmlHitWafChallenge()
    {
        var fullDigikalaJson = BuildFullDigikalaV2SampleJson();
        const string arvanChallengeHtml = "<!doctype html><html><head><title>Just a moment</title></head><body><script>window._arvan_challenge=1;</script></body></html>";

        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://api.digikala.com/v2/product/20672612/"), ProductUrlImportService.MaxJsonBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden));
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://www.digikala.com/product/dkp-20672612/"), ProductUrlImportService.MaxHtmlBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafeExternalHttpResponse(
                HttpStatusCode.OK,
                "text/html",
                Encoding.UTF8.GetBytes(arvanChallengeHtml),
                new Uri("https://www.digikala.com/product/dkp-20672612/")));

        var mockBrowserFetcher = new Mock<IBrowserProductFetcher>();
        mockBrowserFetcher.SetupGet(b => b.IsAvailable).Returns(true);
        mockBrowserFetcher
            .Setup(b => b.FetchDigikalaProductAsync(
                new Uri("https://www.digikala.com/product/dkp-20672612/"),
                "20672612",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BrowserFetchResult(true, "application/json", fullDigikalaJson, HttpStatusCode.OK));

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var importService = new ProductUrlImportService(
            mockSafeClient.Object,
            _imageHelper,
            memoryCache,
            browserFetcher: mockBrowserFetcher.Object);

        var controller = CreateProductController();
        controller.ControllerContext = BuildControllerContext(authenticated: true, userId: "editor-1");
        var userService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);

        var okAction = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto
            {
                Url = "https://www.digikala.com/product/dkp-20672612/test/?product_id=20672612&variant_id=83017022"
            },
            importService,
            userService.Object);

        var ok = Assert.IsType<OkObjectResult>(okAction);
        var env = Assert.IsType<ApiResponse<ImportProductFromUrlResponseDto>>(ok.Value);
        Assert.Equal(ProductUrlImportService.StrategyDigikalaBrowserCdp, env.Data!.FetchStrategy);
        Assert.Equal("83017022", env.Data.NormalizedProduct!.SelectedVariant!.Id);

        // When browser also returns 403 challenge (e.g. geo-blocked host IP), diagnostics record all 3 attempted strategies and WAF reason
        var failingBrowserMock = new Mock<IBrowserProductFetcher>();
        failingBrowserMock.SetupGet(b => b.IsAvailable).Returns(true);
        failingBrowserMock
            .Setup(b => b.FetchDigikalaProductAsync(It.IsAny<Uri>(), "20672699", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BrowserFetchResult(false, "text/plain", string.Empty, HttpStatusCode.Forbidden, "browser upstream HTTP 403"));

        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://api.digikala.com/v2/product/20672699/"), ProductUrlImportService.MaxJsonBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden));
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://www.digikala.com/product/dkp-20672699/"), ProductUrlImportService.MaxHtmlBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafeExternalHttpResponse(
                HttpStatusCode.OK,
                "text/html",
                Encoding.UTF8.GetBytes(arvanChallengeHtml),
                new Uri("https://www.digikala.com/product/dkp-20672699/")));

        var failingService = new ProductUrlImportService(
            mockSafeClient.Object,
            _imageHelper,
            memoryCache,
            browserFetcher: failingBrowserMock.Object);

        var errAction = await controller.ImportFromUrl(
            new ImportProductFromUrlRequestDto { Url = "https://www.digikala.com/product/dkp-20672699/" },
            failingService,
            userService.Object);

        var obj = Assert.IsType<ObjectResult>(errAction);
        Assert.Equal(StatusCodes.Status502BadGateway, obj.StatusCode);
        var apiError = Assert.IsType<ApiErrorResponse>(obj.Value);
        Assert.Equal(
            new[]
            {
                ProductUrlImportService.StrategyDigikalaV2Api,
                ProductUrlImportService.StrategyDigikalaHtml,
                ProductUrlImportService.StrategyDigikalaBrowserCdp
            },
            apiError.AttemptedStrategies);
        Assert.Contains("arvancloud WAF/JS challenge", apiError.Details);
    }

    [Fact]
    public async Task HeadlessBrowserProductFetcher_BuildsProxyArgs_EnforcesSsrf_AndNegotiatesHttp2InSafeClient()
    {
        var opts = new CatalogImportOptions
        {
            EnableHeadlessBrowserFallback = true,
            BrowserExecutablePath = "/custom/chrome",
            ProxyUrl = "socks5://proxy-user:proxy-pass@185.55.225.10:1080"
        };

        var resolved = HeadlessBrowserProductFetcher.ResolveBrowserExecutablePath(
            opts,
            p => string.Equals(p, "/custom/chrome", StringComparison.Ordinal));
        Assert.Equal("/custom/chrome", resolved);

        var args = HeadlessBrowserProductFetcher.BuildBrowserArguments(
            "C:\\temp\\cdp-test",
            opts,
            out var pUser,
            out var pPass);
        Assert.Contains("--headless=new", args);
        Assert.Contains("--proxy-server=socks5://185.55.225.10:1080", args);
        Assert.Equal("proxy-user", pUser);
        Assert.Equal("proxy-pass", pPass);

        var fetcher = new HeadlessBrowserProductFetcher(
            Options.Create(opts),
            fileExists: p => string.Equals(p, "/custom/chrome", StringComparison.Ordinal));
        Assert.True(fetcher.IsAvailable);

        await Assert.ThrowsAsync<SsrfValidationException>(() =>
            fetcher.FetchDigikalaProductAsync(new Uri("http://127.0.0.1/admin"), "123"));

        // Verify SafeExternalHttpClient sets HTTP/2 RequestVersionOrHigher
        Version? capturedVersion = null;
        HttpVersionPolicy? capturedPolicy = null;
        using var httpClient = new HttpClient(new StubHttpMessageHandler((req, _) =>
        {
            capturedVersion = req.Version;
            capturedPolicy = req.VersionPolicy;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("{}"))
            });
        }));

        var safeClient = new SafeExternalHttpClient(
            httpClient,
            dnsResolver: (_, _) => Task.FromResult(new[] { IPAddress.Parse("185.143.234.10") }));
        await safeClient.GetAsync(new Uri("https://api.digikala.com/v2/product/20672612/"), 1024, "application/json");

        Assert.Equal(HttpVersion.Version20, capturedVersion);
        Assert.Equal(HttpVersionPolicy.RequestVersionOrHigher, capturedPolicy);
    }

    [Fact]
    public async Task CategoryController_BulkSyncCategoryAttributes_RelationalTransaction_UpsertsDefinitionsOptionsAndRespectsParentInheritance()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using var dbContext = new SqliteTestAppDbContext(dbOptions);
        await dbContext.Database.EnsureCreatedAsync();

        // Seed parent category ("کالای دیجیتال") and child category ("گوشی موبایل")
        var parentCategory = new Category { Name = "کالای دیجیتال", Description = "Digital" };
        dbContext.Categories.Add(parentCategory);
        await dbContext.SaveChangesAsync();

        var childCategory = new Category { Name = "گوشی موبایل", Description = "Phones", ParentId = parentCategory.Id };
        dbContext.Categories.Add(childCategory);
        await dbContext.SaveChangesAsync();

        // Seed existing attributes:
        // 1) "brand_origin" already linked to parentCategory (should NOT be duplicated on childCategory; IsInherited = true)
        var inheritedAttr = new AttributeDefinition
        {
            Code = "brand_origin",
            Name = "کشور سازنده",
            DataType = AttributeDataType.String,
            IsFilterable = true,
            IsSearchable = true
        };
        // 2) "internal_memory" with Persian "ظرفیت حافظه داخلی" and one existing option "128 گیگابایت"
        var memoryAttr = new AttributeDefinition
        {
            Code = "internal_memory",
            Name = "ظرفیت حافظه داخلی",
            DataType = AttributeDataType.Select,
            IsFilterable = true,
            IsSearchable = true,
            Options = new List<AttributeOption>
            {
                new() { Value = "128 گیگابایت", Label = "128 گیگابایت", SortOrder = 1, IsActive = true }
            }
        };
        dbContext.AttributeDefinitions.AddRange(inheritedAttr, memoryAttr);
        await dbContext.SaveChangesAsync();

        dbContext.CategoryAttributeDefinitions.Add(new CategoryAttributeDefinition
        {
            CategoryId = parentCategory.Id,
            AttributeDefinitionId = inheritedAttr.Id,
            IsFilterable = true,
            SortOrder = 1
        });
        await dbContext.SaveChangesAsync();

        dbContext.ChangeTracker.Clear();

        var cacheMock = new Mock<IDistributedCache>();
        var unitOfWork = new UnitOfWork(dbContext, cacheMock.Object);

        var mapsterConfig = new TypeAdapterConfig();
        new CategoryMappingProfile().Register(mapsterConfig);
        new ProductMappingProfile().Register(mapsterConfig);
        new BrandMappingProfile().Register(mapsterConfig);
        var mapper = new ServiceMapper(null!, mapsterConfig);

        var categoryAttributeService = new CategoryAttributeService(unitOfWork, mapper);
        var categoryService = new CategoryService(
            unitOfWork,
            new Mock<ICurrentUserService>().Object,
            mapper,
            _imageHelper,
            null,
            categoryAttributeService);
        var homeCacheMock = new Mock<IHomeCacheService>();

        var controller = new CategoryController(
            categoryService,
            categoryAttributeService,
            _imageHelper,
            homeCacheMock.Object)
        {
            ControllerContext = BuildControllerContext(authenticated: true, userId: "cat-editor")
        };

        // 1. Forbidden without catalog.categories.write (even when user has catalog.products.write)
        var productOnlyUser = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);
        var forbiddenResult = await controller.BulkSyncCategoryAttributes(
            childCategory.Id,
            new BulkSyncCategoryAttributesRequestDto(),
            productOnlyUser.Object);

        var forbiddenObj = Assert.IsType<ObjectResult>(forbiddenResult);
        Assert.Equal(StatusCodes.Status403Forbidden, forbiddenObj.StatusCode);

        // 2. Authorized with catalog.categories.write: bulk-sync 4 items in a single transaction
        var categoryWriterUser = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogCategoriesWrite);
        var veryLongCode = "spec_" + new string('a', 115); // 120 chars (> 100 DB MaxLength)

        var syncRequest = new BulkSyncCategoryAttributesRequestDto
        {
            Items = new List<UpsertCategoryAttributeItemDto>
            {
                // Matches inheritedAttr by uppercase Code -> should reuse parent assignment (IsInherited = true)
                new()
                {
                    Code = "BRAND_ORIGIN",
                    Name = "کشور سازنده",
                    DataType = "String",
                    SortOrder = 1
                },
                // Different Code, but matches memoryAttr by Arabic ي/ك normalized Name -> appends "256 گیگابایت" & "512 گیگابایت"
                new()
                {
                    Code = "digikala_storage_spec",
                    Name = "ظرفيت حافظه داخلي",
                    DataType = "Select",
                    SortOrder = 2,
                    EnsureOptionValues = new List<string> { "128 گیگابایت", "256 گیگابایت", "512 گیگابایت" }
                },
                // Brand new Decimal attribute with Unit
                new()
                {
                    Code = "weight_grams",
                    Name = "وزن",
                    DataType = "Decimal",
                    Unit = "گرم",
                    IsComparable = true,
                    SortOrder = 3
                },
                // Brand new MultiSelect attribute with >100-char code
                new()
                {
                    Code = veryLongCode,
                    Name = "فناوری‌های ارتباطی",
                    DataType = "MultiSelect",
                    SortOrder = 4,
                    EnsureOptionValues = new List<string> { "5G", "NFC", "Wi-Fi 7" }
                }
            }
        };

        var okAction = await controller.BulkSyncCategoryAttributes(
            childCategory.Id,
            syncRequest,
            categoryWriterUser.Object);

        var okResult = Assert.IsType<OkObjectResult>(okAction);
        var resolvedList = Assert.IsAssignableFrom<IReadOnlyList<ResolvedCategoryAttributeDto>>(okResult.Value);
        Assert.Equal(4, resolvedList.Count);
        homeCacheMock.Verify(h => h.Invalidate(), Times.Once);

        // Verify item 1: inherited from parentCategory without duplicate link row
        var resolvedInherited = resolvedList.Single(r => r.AttributeDefinitionId == inheritedAttr.Id);
        Assert.True(resolvedInherited.IsInherited);
        Assert.Equal(parentCategory.Id, resolvedInherited.CategoryId);
        Assert.True(resolvedInherited.Id > 0);

        // Verify item 2: matched existing memoryAttr by normalized Persian name and added 2 new options (total 3)
        var resolvedMemory = resolvedList.Single(r => r.AttributeDefinitionId == memoryAttr.Id);
        Assert.False(resolvedMemory.IsInherited);
        Assert.Equal(childCategory.Id, resolvedMemory.CategoryId);
        Assert.Equal(3, resolvedMemory.Options.Count);
        Assert.Equal(3, resolvedMemory.AttributeOptionIds.Count);
        Assert.All(resolvedMemory.AttributeOptionIds, id => Assert.True(id > 0));
        Assert.True(resolvedMemory.OptionIdsByValue.ContainsKey("256 گیگابایت"));
        Assert.True(resolvedMemory.OptionIdsByValue.ContainsKey("512 گیگابایت"));

        // Verify item 3: new Decimal attribute
        var resolvedWeight = resolvedList.Single(r => r.Code == "weight_grams");
        Assert.Equal(AttributeDataType.Decimal, resolvedWeight.DataType);
        Assert.Equal("گرم", resolvedWeight.Unit);
        Assert.True(resolvedWeight.AttributeDefinitionId > 0);
        Assert.True(resolvedWeight.Id > 0);

        // Verify item 4: >100-char code truncated deterministically to <= 100 chars with 3 MultiSelect options
        var resolvedConnectivity = resolvedList.Single(r => r.Name == "فناوری‌های ارتباطی");
        Assert.True(resolvedConnectivity.Code.Length <= 100);
        Assert.Equal(AttributeDataType.MultiSelect, resolvedConnectivity.DataType);
        Assert.Equal(3, resolvedConnectivity.AttributeOptionIds.Count);

        // Verify database state directly: total 4 AttributeDefinitions (2 seeded + 2 created), 4 CategoryAttributeDefinitions (1 parent + 3 child)
        Assert.Equal(4, await dbContext.AttributeDefinitions.CountAsync());
        Assert.Equal(1, await dbContext.CategoryAttributeDefinitions.CountAsync(ca => ca.CategoryId == parentCategory.Id));
        Assert.Equal(3, await dbContext.CategoryAttributeDefinitions.CountAsync(ca => ca.CategoryId == childCategory.Id));

        // 3. Non-existent category -> 404 NotFound
        var notFoundAction = await controller.BulkSyncCategoryAttributes(
            999999,
            syncRequest,
            categoryWriterUser.Object);

        var notFoundResult = Assert.IsType<NotFoundObjectResult>(notFoundAction);
        Assert.Equal(StatusCodes.Status404NotFound, notFoundResult.StatusCode);
    }

    private ProductController CreateProductController()
    {
        return new ProductController(
            productService: new Mock<IProductService>().Object,
            attributeService: null!,
            dimensionsService: null!,
            reviewService: null!,
            stockService: null!,
            variantService: null!,
            imageService: null!,
            supplierService: null!,
            tagService: null!,
            unitPriceService: null!,
            imageHelper: _imageHelper,
            homeCacheService: new Mock<IHomeCacheService>().Object);
    }

    private static Mock<IUserService> BuildUserServiceWithPermissions(bool found, params string[] permissions)
    {
        var mock = new Mock<IUserService>();
        mock.Setup(s => s.TryGetEffectivePermissionsAsync(It.IsAny<string>()))
            .ReturnsAsync((found, (IReadOnlyList<string>)permissions));
        return mock;
    }

    private static ControllerContext BuildControllerContext(
        bool authenticated,
        string userId = "user-1",
        bool isAdminClaim = false,
        IEnumerable<string>? roles = null,
        IEnumerable<string>? claimPermissions = null)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/test";

        if (authenticated)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userId),
                new("sub", userId)
            };

            if (isAdminClaim)
                claims.Add(new Claim("isAdmin", "true"));

            if (roles != null)
            {
                foreach (var role in roles)
                    claims.Add(new Claim(ClaimTypes.Role, role));
            }

            if (claimPermissions != null)
            {
                foreach (var perm in claimPermissions)
                    claims.Add(new Claim("permission", perm));
            }

            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "TestBearer"));
        }
        else
        {
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity());
        }

        return new ControllerContext { HttpContext = httpContext };
    }

    private static byte[] CreateRasterBytes(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(45, 110, 200));
            using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
            canvas.DrawCircle(width / 2f, height / 2f, Math.Min(width, height) / 4f, paint);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request, cancellationToken);
    }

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
}
