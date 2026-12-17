using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Application.Common;
using Presentation.Models;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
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

        var mockSafeClient = new Mock<ISafeExternalHttpClient>();
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://dkstatics-public.digikala.com/digikala-products/prod.png"), ProductUrlImportService.MaxImageBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SafeExternalHttpResponse(HttpStatusCode.OK, "image/png", largeProductPng, new Uri("https://dkstatics-public.digikala.com/digikala-products/prod.png")));
        mockSafeClient
            .Setup(c => c.GetAsync(new Uri("https://dkstatics-public.digikala.com/digikala-brands/logo.jpg"), ProductUrlImportService.MaxImageBytes, It.IsAny<string>(), It.IsAny<CancellationToken>()))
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

        // 2. Same user with catalog.brands.write CAN upload brand logo -> resized <= 400x400 WebP + 300px thumb
        var brandUploadRes = await mediaController.UploadFromUrl(
            new UploadMediaFromUrlRequestDto
            {
                ImageUrl = "https://dkstatics-public.digikala.com/digikala-brands/logo.jpg",
                EntityType = "brand",
                Folder = "brands"
            },
            importService,
            brandOnlyUserService.Object);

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

        // 3. User with catalog.products.write uploads 1800x1200 product image -> resized to 1200x800 WebP + 300x200 thumb
        var productUserService = BuildUserServiceWithPermissions(found: true, PermissionCatalog.CatalogProductsWrite);
        var productUploadRes = await mediaController.UploadFromUrl(
            new UploadMediaFromUrlRequestDto
            {
                ImageUrl = "https://dkstatics-public.digikala.com/digikala-products/prod.png",
                EntityType = "product",
                Folder = "products"
            },
            importService,
            productUserService.Object);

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
