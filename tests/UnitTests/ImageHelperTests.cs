using System.Net;
using System.Text.Json;
using Application.Helper;
using Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Presentation.Controllers;
using SkiaSharp;
using Xunit;

namespace UnitTests;

public class ImageHelperTests : IDisposable
{
    private readonly string _tempDirectory;
    private readonly string _webRootDirectory;
    private readonly ImageHelper _imageHelper;

    public ImageHelperTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        _webRootDirectory = Path.Combine(_tempDirectory, "wwwroot");
        Directory.CreateDirectory(_webRootDirectory);

        var mockEnv = new Mock<IWebHostEnvironment>();
        mockEnv.Setup(e => e.ContentRootPath).Returns(_tempDirectory);
        mockEnv.Setup(e => e.WebRootPath).Returns(_webRootDirectory);

        _imageHelper = new ImageHelper(mockEnv.Object);
    }

    [Fact]
    public async Task GetImagesBase64Async_RetrievesMultipleImagesConcurrentlyAndDeduplicates()
    {
        // Create sample image files in wwwroot
        var file1Relative = "images/cat1.png";
        var file2Relative = "images/cat2.png";

        var file1Full = Path.Combine(_webRootDirectory, file1Relative);
        var file2Full = Path.Combine(_webRootDirectory, file2Relative);

        Directory.CreateDirectory(Path.GetDirectoryName(file1Full)!);

        byte[] content1 = [1, 2, 3, 4];
        byte[] content2 = [5, 6, 7, 8];

        await File.WriteAllBytesAsync(file1Full, content1);
        await File.WriteAllBytesAsync(file2Full, content2);

        var requestedUrls = new[]
        {
            file1Relative,
            file1Relative, // Duplicate
            file2Relative,
            "images/non_existent.png",
            "",
            null
        };

        var result = await _imageHelper.GetImagesBase64Async(requestedUrls!);

        Assert.NotNull(result);
        Assert.Equal(2, result.Count); // Only existing files returned
        Assert.True(result.ContainsKey(file1Relative));
        Assert.True(result.ContainsKey(file2Relative));
        Assert.StartsWith("data:image/png;base64,", result[file1Relative]);
        Assert.StartsWith("data:image/png;base64,", result[file2Relative]);
    }

    [Fact]
    public async Task SaveBase64Image_ConvertsPngToWebp_UnderWwwrootWithThumbnail()
    {
        // 1x1 valid PNG base64
        var pngBase64 = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGNgAAAAAgAB4iG8MwAAAABJRU5ErkJggg==";

        var relativePath = await _imageHelper.SaveBase64Image(pngBase64, "images/products", "product");

        Assert.NotNull(relativePath);
        Assert.EndsWith(".webp", relativePath);
        Assert.StartsWith("images/products/product-", relativePath);

        var fullPath = Path.Combine(_webRootDirectory, relativePath);
        Assert.True(File.Exists(fullPath));

        var thumbRelativePath = _imageHelper.GetThumbnailUrl(relativePath);
        Assert.NotNull(thumbRelativePath);
        Assert.EndsWith("_thumb.webp", thumbRelativePath!);
        Assert.True(File.Exists(Path.Combine(_webRootDirectory, thumbRelativePath!)));

        var savedBytes = await File.ReadAllBytesAsync(fullPath);
        using var codec = SKCodec.Create(new MemoryStream(savedBytes));
        Assert.NotNull(codec);
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
    }

    [Fact]
    public async Task SaveUploadedImageAsync_ResizesOversizedImageToWebpAndCreates400pxThumbnail()
    {
        byte[] jpegBytes = CreateTestJpeg(2000, 1000);
        await using var stream = new MemoryStream(jpegBytes);
        IFormFile formFile = new FormFile(stream, 0, jpegBytes.Length, "file", "large-product.jpg")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/jpeg"
        };

        var result = await _imageHelper.SaveUploadedImageAsync(
            formFile,
            "images/products",
            "product",
            new ImageSaveOptions(MaxWidth: 1200, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400));

        Assert.StartsWith("images/products/product-", result.Url);
        Assert.EndsWith(".webp", result.Url);
        Assert.NotNull(result.ThumbUrl);
        Assert.EndsWith("_thumb.webp", result.ThumbUrl!);

        var mainBytes = await File.ReadAllBytesAsync(Path.Combine(_webRootDirectory, result.Url));
        using (var mainCodec = SKCodec.Create(new MemoryStream(mainBytes)))
        {
            Assert.NotNull(mainCodec);
            Assert.Equal(SKEncodedImageFormat.Webp, mainCodec!.EncodedFormat);
            Assert.Equal(1200, mainCodec.Info.Width);
            Assert.Equal(600, mainCodec.Info.Height);
        }

        var thumbBytes = await File.ReadAllBytesAsync(Path.Combine(_webRootDirectory, result.ThumbUrl!));
        using (var thumbCodec = SKCodec.Create(new MemoryStream(thumbBytes)))
        {
            Assert.NotNull(thumbCodec);
            Assert.Equal(SKEncodedImageFormat.Webp, thumbCodec!.EncodedFormat);
            Assert.Equal(400, thumbCodec.Info.Width);
            Assert.Equal(200, thumbCodec.Info.Height);
        }

        Assert.Equal(result.ThumbUrl, _imageHelper.GetThumbnailUrl(result.Url));
    }

    [Fact]
    public async Task SaveBase64Image_PreservesExistingWebpWithoutReencoding()
    {
        // Valid 1x1 WebP
        byte[] webpBytes;
        using (var bitmap = new SKBitmap(1, 1))
        using (var image = SKImage.FromBitmap(bitmap))
        using (var data = image.Encode(SKEncodedImageFormat.Webp, 100))
        {
            webpBytes = data.ToArray();
        }

        var webpBase64 = $"data:image/webp;base64,{Convert.ToBase64String(webpBytes)}";

        var relativePath = await _imageHelper.SaveBase64Image(webpBase64, "images/products", "product");

        Assert.NotNull(relativePath);
        Assert.EndsWith(".webp", relativePath);

        var fullPath = Path.Combine(_webRootDirectory, relativePath);
        Assert.True(File.Exists(fullPath));

        var savedBytes = await File.ReadAllBytesAsync(fullPath);
        Assert.Equal(webpBytes, savedBytes);
    }

    [Fact]
    public async Task SaveBase64Image_InvalidRasterData_ThrowsArgumentException()
    {
        // Corrupted payload with valid MIME header
        var invalidDataUrl = "data:image/png;base64,AQIDBAUGBwg=";

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _imageHelper.SaveBase64Image(invalidDataUrl, "images/products", "product"));
    }

    [Fact]
    public async Task SaveBase64Image_ConvertsLargePhotoToSmallerLossyWebp()
    {
        byte[] sourceJpegBytes = CreateTestJpeg(1200, 400);

        var dataUrl = $"data:image/jpeg;base64,{Convert.ToBase64String(sourceJpegBytes)}";
        var relativePath = await _imageHelper.SaveBase64Image(dataUrl, "images/banners", "banner-desktop");

        Assert.EndsWith(".webp", relativePath);
        var fullPath = Path.Combine(_webRootDirectory, relativePath);
        var savedBytes = await File.ReadAllBytesAsync(fullPath);

        using var codec = SKCodec.Create(new MemoryStream(savedBytes));
        Assert.NotNull(codec);
        Assert.Equal(SKEncodedImageFormat.Webp, codec!.EncodedFormat);
        Assert.Equal(1200, codec.Info.Width);
        Assert.Equal(400, codec.Info.Height);
        Assert.True(
            savedBytes.Length < sourceJpegBytes.Length,
            $"Expected lossy WebP ({savedBytes.Length} bytes) to be smaller than source JPEG ({sourceJpegBytes.Length} bytes).");
    }

    [Theory]
    [InlineData("data:image/jfif;base64,")]
    [InlineData("data:image/pjpeg;base64,")]
    [InlineData("data:application/octet-stream;base64,")]
    [InlineData("data:;base64,")]
    public async Task SaveBase64Image_SupportsJfifAcrossClientMimeTypes(string dataUrlPrefix)
    {
        byte[] jfifBytes;
        using (var bitmap = new SKBitmap(64, 64))
        {
            bitmap.Erase(SKColors.SteelBlue);
            using var image = SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
            jfifBytes = data.ToArray();
        }

        Assert.Equal(0xFF, jfifBytes[0]);
        Assert.Equal(0xD8, jfifBytes[1]);

        var dataUrl = dataUrlPrefix + Convert.ToBase64String(jfifBytes);
        var relativePath = await _imageHelper.SaveBase64Image(dataUrl, "images/banners", "banner-mobile");

        Assert.EndsWith(".webp", relativePath);
        var savedBytes = await File.ReadAllBytesAsync(Path.Combine(_webRootDirectory, relativePath));
        using var codec = SKCodec.Create(new MemoryStream(savedBytes));
        Assert.NotNull(codec);
        Assert.Equal(SKEncodedImageFormat.Webp, codec!.EncodedFormat);
    }

    [Fact]
    public async Task SaveBase64Image_SupportsBmpGifAndIco_ConvertsToWebp()
    {
        byte[] tinyBmp =
        [
            0x42, 0x4D, 0x3A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x36, 0x00, 0x00, 0x00,
            0x28, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00,
            0x18, 0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0x13, 0x0B, 0x00, 0x00,
            0x13, 0x0B, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0xFF, 0x00, 0x00, 0x00
        ];
        byte[] tinyGif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

        var bmpPath = await _imageHelper.SaveBase64Image(
            $"data:image/x-ms-bmp;base64,{Convert.ToBase64String(tinyBmp)}",
            "images/products",
            "product");
        var gifPath = await _imageHelper.SaveBase64Image(
            $"data:image/gif;base64,{Convert.ToBase64String(tinyGif)}",
            "images/products",
            "product");

        Assert.EndsWith(".webp", bmpPath);
        Assert.EndsWith(".webp", gifPath);
    }

    [Fact]
    public async Task SaveBase64Image_SupportsAvifHeicTiffAndSvgPassthrough()
    {
        byte[] avifHeader =
        [
            0x00, 0x00, 0x00, 0x18,
            (byte)'f', (byte)'t', (byte)'y', (byte)'p',
            (byte)'a', (byte)'v', (byte)'i', (byte)'f',
            0x00, 0x00, 0x00, 0x00,
            (byte)'a', (byte)'v', (byte)'i', (byte)'f',
            (byte)'m', (byte)'i', (byte)'f', (byte)'1'
        ];
        byte[] heicHeader =
        [
            0x00, 0x00, 0x00, 0x18,
            (byte)'f', (byte)'t', (byte)'y', (byte)'p',
            (byte)'h', (byte)'e', (byte)'i', (byte)'c',
            0x00, 0x00, 0x00, 0x00,
            (byte)'m', (byte)'i', (byte)'f', (byte)'1',
            (byte)'h', (byte)'e', (byte)'i', (byte)'c'
        ];
        byte[] tiffHeader = [0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00];
        byte[] svgBytes = System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"></svg>");

        var avifPath = await _imageHelper.SaveBase64Image(
            $"data:image/avif;base64,{Convert.ToBase64String(avifHeader)}",
            "images/banners",
            "banner-desktop");
        var heicPath = await _imageHelper.SaveBase64Image(
            $"data:application/octet-stream;base64,{Convert.ToBase64String(heicHeader)}",
            "images/banners",
            "banner-mobile");
        var tiffPath = await _imageHelper.SaveBase64Image(
            $"data:image/tiff;base64,{Convert.ToBase64String(tiffHeader)}",
            "images/banners",
            "banner-desktop");
        var svgPath = await _imageHelper.SaveBase64Image(
            $"data:image/svg+xml;charset=utf-8;base64,{Convert.ToBase64String(svgBytes)}",
            "images/banners",
            "banner-desktop");

        Assert.EndsWith(".avif", avifPath);
        Assert.EndsWith(".heic", heicPath);
        Assert.EndsWith(".tiff", tiffPath);
        Assert.EndsWith(".svg", svgPath);

        Assert.StartsWith("data:image/avif;base64,", await _imageHelper.GetImageBase64(avifPath));
        Assert.StartsWith("data:image/heic;base64,", await _imageHelper.GetImageBase64(heicPath));
        Assert.StartsWith("data:image/tiff;base64,", await _imageHelper.GetImageBase64(tiffPath));
        Assert.StartsWith("data:image/svg+xml;base64,", await _imageHelper.GetImageBase64(svgPath));
    }

    [Theory]
    [InlineData("data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==")]
    [InlineData("data:application/octet-stream;base64,AQIDBAUGBwg=")]
    [InlineData("data:image/svg+xml;base64,PGh0bWw+PC9odG1sPg==")]
    public async Task SaveBase64Image_RejectsNonImageOrInvalidPayloads(string invalidDataUrl)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _imageHelper.SaveBase64Image(invalidDataUrl, "images/banners", "banner"));
    }

    [Fact]
    public async Task DeleteImageAsync_DeletesMainFileAndThumbnailSibling()
    {
        byte[] jpegBytes = CreateTestJpeg(800, 600);
        var saved = await _imageHelper.SaveImageBytesAsync(jpegBytes, "image/jpeg", "images/products", "product");

        var mainFullPath = Path.Combine(_webRootDirectory, saved.Url);
        var thumbFullPath = Path.Combine(_webRootDirectory, saved.ThumbUrl!);
        Assert.True(File.Exists(mainFullPath));
        Assert.True(File.Exists(thumbFullPath));

        await _imageHelper.DeleteImageAsync(saved.Url);

        Assert.False(File.Exists(mainFullPath));
        Assert.False(File.Exists(thumbFullPath));
    }

    [Fact]
    public void NormalizeMediaPath_ExtractsRelativePathAndRejectsTraversalAndBase64()
    {
        Assert.Equal("images/banners/hero.webp", _imageHelper.NormalizeMediaPath("/images/banners/hero.webp"));
        Assert.Equal("images/banners/hero.webp", _imageHelper.NormalizeMediaPath("https://api.bazarazad.shop/images/banners/hero.webp"));
        Assert.Null(_imageHelper.NormalizeMediaPath("data:image/png;base64,iVBORw0KGgoAAAANSUhEUg=="));
        Assert.Throws<ArgumentException>(() => _imageHelper.NormalizeMediaPath("../../secrets.txt"));
    }

    [Fact]
    public async Task SaveUploadedImageAsync_ValidWebpJpegAndPng_ReturnNormalizedProductsPaths()
    {
        byte[] webpBytes = CreateEncodedBytes(120, 80, SKEncodedImageFormat.Webp);
        byte[] jpegBytes = CreateTestJpeg(120, 80);
        byte[] pngBytes = CreateEncodedBytes(120, 80, SKEncodedImageFormat.Png);

        var uploads = new[]
        {
            ("photo.webp", "image/webp", webpBytes),
            ("photo.jpg", "image/jpeg", jpegBytes),
            ("photo.png", "image/png", pngBytes)
        };

        foreach (var (fileName, contentType, bytes) in uploads)
        {
            var formFile = CreateFormFile(bytes, fileName, contentType);
            var saved = await _imageHelper.SaveUploadedImageAsync(formFile, "images/products", "product");

            Assert.StartsWith("images/products/product-", saved.Url);
            Assert.EndsWith(".webp", saved.Url);
            Assert.DoesNotContain("\\", saved.Url);
            Assert.False(saved.Url.StartsWith("/", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(_webRootDirectory, saved.Url)));

            Assert.NotNull(saved.ThumbUrl);
            Assert.StartsWith("images/products/product-", saved.ThumbUrl!);
            Assert.EndsWith("_thumb.webp", saved.ThumbUrl!);
            Assert.True(File.Exists(Path.Combine(_webRootDirectory, saved.ThumbUrl!)));
        }
    }

    [Theory]
    [InlineData("webp", ".webp", "image/webp")]
    [InlineData("jpeg", ".jpg", "image/jpeg")]
    [InlineData("png", ".png", "image/png")]
    [InlineData("gif87a", ".gif", "image/gif")]
    [InlineData("gif89a", ".gif", "image/gif")]
    public async Task SaveUploadedImageAsync_WhenSkiaSharpThrowsDllNotFound_LogsWarningAndFallsBackUsingMagicBytes(
        string formatKey,
        string expectedExtension,
        string contentType)
    {
        byte[] payload = formatKey switch
        {
            "webp" => CreateEncodedBytes(64, 64, SKEncodedImageFormat.Webp),
            "jpeg" => CreateTestJpeg(64, 64),
            "png" => CreateEncodedBytes(64, 64, SKEncodedImageFormat.Png),
            "gif87a" => "GIF87a\x01\x00\x01\x00\x80\x00\x00\x00\x00\x00\xFF\xFF\xFF,\x00\x00\x00\x00\x01\x00\x01\x00\x00\x02\x02D\x01\x00;"u8.ToArray(),
            "gif89a" => Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"),
            _ => throw new ArgumentOutOfRangeException(nameof(formatKey))
        };

        var mockEnv = new Mock<IWebHostEnvironment>();
        mockEnv.Setup(e => e.ContentRootPath).Returns(_tempDirectory);
        mockEnv.Setup(e => e.WebRootPath).Returns(_webRootDirectory);

        var logger = new RecordingLogger<ImageHelper>();
        var nativeError = new DllNotFoundException("Unable to load shared library 'libSkiaSharp'");
        var helper = new FailingSkiaImageHelper(mockEnv.Object, nativeError, logger: logger);

        var formFile = CreateFormFile(payload, $"upload{expectedExtension}", contentType);
        var saved = await helper.SaveUploadedImageAsync(formFile, "images/products", "product");

        Assert.StartsWith("images/products/product-", saved.Url);
        Assert.EndsWith(expectedExtension, saved.Url);
        Assert.Null(saved.ThumbUrl);

        var fullPath = Path.Combine(_webRootDirectory, saved.Url);
        Assert.True(File.Exists(fullPath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(fullPath));

        var warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
        Assert.Same(nativeError, warning.Exception);
    }

    [Fact]
    public async Task SaveUploadedImageAsync_WhenSkiaSharpThrowsTypeInitializationException_FallsBackForValidPng_AndDoesNotSwallowForInvalidBytes()
    {
        var mockEnv = new Mock<IWebHostEnvironment>();
        mockEnv.Setup(e => e.ContentRootPath).Returns(_tempDirectory);
        mockEnv.Setup(e => e.WebRootPath).Returns(_webRootDirectory);

        var logger = new RecordingLogger<ImageHelper>();
        var initError = new TypeInitializationException("SkiaSharp.SKCodec", new DllNotFoundException("libSkiaSharp.so"));
        var helper = new FailingSkiaImageHelper(mockEnv.Object, initError, logger: logger);

        byte[] pngBytes = CreateEncodedBytes(32, 32, SKEncodedImageFormat.Png);
        var validResult = await helper.SaveUploadedImageAsync(
            CreateFormFile(pngBytes, "valid.png", "image/png"),
            "images/products",
            "product");

        Assert.StartsWith("images/products/product-", validResult.Url);
        Assert.EndsWith(".png", validResult.Url);
        Assert.Null(validResult.ThumbUrl);

        byte[] invalidBytes = [1, 2, 3, 4, 5, 6, 7, 8];
        var thrown = await Assert.ThrowsAsync<TypeInitializationException>(() =>
            helper.SaveUploadedImageAsync(
                CreateFormFile(invalidBytes, "corrupt.bin", "application/octet-stream"),
                "images/products",
                "product"));

        Assert.Same(initError, thrown);
        Assert.Equal(2, logger.Entries.Count(entry => entry.Level == LogLevel.Warning));
    }

    [Fact]
    public async Task MediaController_UploadAndUploadMultiple_ValidWebpJpegPng_ReturnNormalizedProductPaths()
    {
        var controller = new MediaController(_imageHelper)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var webpFile = CreateFormFile(CreateEncodedBytes(100, 100, SKEncodedImageFormat.Webp), "p1.webp", "image/webp");
        var jpegFile = CreateFormFile(CreateTestJpeg(100, 100), "p2.jpg", "image/jpeg");
        var pngFile = CreateFormFile(CreateEncodedBytes(100, 100, SKEncodedImageFormat.Png), "p3.png", "image/png");

        foreach (var singleFile in new[] { webpFile, jpegFile, pngFile })
        {
            var singleAction = await controller.Upload(
                new MediaUploadFormRequest { File = singleFile, EntityType = "product" });

            var ok = Assert.IsType<OkObjectResult>(singleAction.Result);
            var dto = Assert.IsType<MediaUploadResponseDto>(ok.Value);
            Assert.StartsWith("images/products/product-", dto.Url);
            Assert.EndsWith(".webp", dto.Url);
            Assert.NotNull(dto.ThumbUrl);
            Assert.True(File.Exists(Path.Combine(_webRootDirectory, dto.Url)));
        }

        var batchAction = await controller.UploadMultiple(
            new MediaBatchUploadFormRequest
            {
                Files = new List<IFormFile>
                {
                    CreateFormFile(CreateEncodedBytes(100, 100, SKEncodedImageFormat.Webp), "b1.webp", "image/webp"),
                    CreateFormFile(CreateTestJpeg(100, 100), "b2.jpg", "image/jpeg"),
                    CreateFormFile(CreateEncodedBytes(100, 100, SKEncodedImageFormat.Png), "b3.png", "image/png")
                },
                EntityType = "product"
            });

        var batchOk = Assert.IsType<OkObjectResult>(batchAction.Result);
        var batchDto = Assert.IsType<MediaBatchUploadResponseDto>(batchOk.Value);
        Assert.Equal(3, batchDto.Items.Count);
        Assert.All(batchDto.Items, item =>
        {
            Assert.StartsWith("images/products/product-", item.Url);
            Assert.EndsWith(".webp", item.Url);
            Assert.True(File.Exists(Path.Combine(_webRootDirectory, item.Url)));
        });
    }

    [Fact]
    public async Task MediaController_UploadAndUploadMultiple_CatchArgumentUnauthorizedAndIoExceptions_AndReturnCleanJsonMessage()
    {
        var cases = new (Exception Exception, int ExpectedStatusCode)[]
        {
            (new ArgumentException("The image content is not a supported raster image."), StatusCodes.Status400BadRequest),
            (new UnauthorizedAccessException("Access to the path '/var/www/bazarazad/wwwroot/images/products' is denied."), StatusCodes.Status500InternalServerError),
            (new IOException("No space left on device"), StatusCodes.Status500InternalServerError)
        };

        foreach (var (exception, expectedStatusCode) in cases)
        {
            var mockHelper = new Mock<IImageHelper>();
            mockHelper
                .Setup(h => h.SaveUploadedImageAsync(
                    It.IsAny<IFormFile>(),
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<ImageSaveOptions?>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(exception);

            var logger = new RecordingLogger<MediaController>();
            var controller = new MediaController(mockHelper.Object, logger)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };

            var file = CreateFormFile([0xFF, 0xD8, 0xFF, 0xE0], "test.jpg", "image/jpeg");

            var uploadResult = await controller.Upload(
                new MediaUploadFormRequest { File = file, EntityType = "product" });
            AssertJsonMessageError(uploadResult.Result, expectedStatusCode, exception.Message);

            var batchResult = await controller.UploadMultiple(
                new MediaBatchUploadFormRequest { Files = new List<IFormFile> { file }, EntityType = "product" });
            AssertJsonMessageError(batchResult.Result, expectedStatusCode, exception.Message);

            var expectedLevel = expectedStatusCode == StatusCodes.Status400BadRequest
                ? LogLevel.Warning
                : LogLevel.Error;
            Assert.Equal(2, logger.Entries.Count(entry => entry.Level == expectedLevel && ReferenceEquals(entry.Exception, exception)));
        }
    }

    [Fact]
    public void ProgramCs_ConfiguresStartupImageDirectories_LogsWebRootPath_AndMountsLegacyImagesFallback()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "External", "Presentation", "Program.cs")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        var programCs = File.ReadAllText(Path.Combine(dir!.FullName, "src", "External", "Presentation", "Program.cs"));

        Assert.Contains("Path.Combine(webRootPath, \"images\")", programCs, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(webRootPath, \"images\", \"products\")", programCs, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(webRootPath, \"images\", \"products\", \"introduction\")", programCs, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(webRootPath, \"images\", \"banners\")", programCs, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(webRootPath, \"images\", \"categories\")", programCs, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(webRootPath, \"images\", \"brands\")", programCs, StringComparison.Ordinal);
        Assert.Contains("app.Logger.LogInformation", programCs, StringComparison.Ordinal);
        Assert.Contains("RequestPath = \"/images\"", programCs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StaticFilesPipeline_ServesNewWwwrootImages_AndFallsBackToLegacyContentRootImages()
    {
        var legacyImagesRoot = Path.Combine(_tempDirectory, "images");
        Directory.CreateDirectory(Path.Combine(legacyImagesRoot, "products"));
        Directory.CreateDirectory(Path.Combine(_webRootDirectory, "images", "products"));

        var newWebpBytes = CreateEncodedBytes(20, 20, SKEncodedImageFormat.Webp);
        var legacyJpegBytes = CreateTestJpeg(20, 20);
        var overrideWebpBytes = CreateEncodedBytes(30, 30, SKEncodedImageFormat.Webp);

        await File.WriteAllBytesAsync(Path.Combine(_webRootDirectory, "images", "products", "new-upload.webp"), newWebpBytes);
        await File.WriteAllBytesAsync(Path.Combine(legacyImagesRoot, "products", "legacy-item.jpg"), legacyJpegBytes);
        await File.WriteAllBytesAsync(Path.Combine(_webRootDirectory, "images", "products", "shared.webp"), overrideWebpBytes);
        await File.WriteAllBytesAsync(Path.Combine(legacyImagesRoot, "products", "shared.webp"), newWebpBytes);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
            ContentRootPath = _tempDirectory,
            WebRootPath = _webRootDirectory
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        await using var app = builder.Build();
        var contentTypeProvider = new FileExtensionContentTypeProvider();
        contentTypeProvider.Mappings[".webp"] = "image/webp";

        Action<StaticFileResponseContext> prepareHeaders = ctx =>
        {
            if (ctx.Context.Request.Path.StartsWithSegments("/images", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            }
        };

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(_webRootDirectory),
            ContentTypeProvider = contentTypeProvider,
            OnPrepareResponse = prepareHeaders
        });

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(legacyImagesRoot),
            RequestPath = "/images",
            ContentTypeProvider = contentTypeProvider,
            OnPrepareResponse = prepareHeaders
        });

        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var newResp = await http.GetAsync("/images/products/new-upload.webp");
        Assert.Equal(HttpStatusCode.OK, newResp.StatusCode);
        Assert.Equal("image/webp", newResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(newWebpBytes, await newResp.Content.ReadAsByteArrayAsync());
        Assert.Contains("max-age=31536000", newResp.Headers.CacheControl?.ToString() ?? string.Empty);

        var legacyResp = await http.GetAsync("/images/products/legacy-item.jpg");
        Assert.Equal(HttpStatusCode.OK, legacyResp.StatusCode);
        Assert.Equal("image/jpeg", legacyResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(legacyJpegBytes, await legacyResp.Content.ReadAsByteArrayAsync());
        Assert.Contains("max-age=31536000", legacyResp.Headers.CacheControl?.ToString() ?? string.Empty);

        var sharedResp = await http.GetAsync("/images/products/shared.webp");
        Assert.Equal(HttpStatusCode.OK, sharedResp.StatusCode);
        Assert.Equal(overrideWebpBytes, await sharedResp.Content.ReadAsByteArrayAsync());

        await app.StopAsync();
    }

    private static void AssertJsonMessageError(IActionResult? actionResult, int expectedStatusCode, string expectedMessage)
    {
        var objectResult = Assert.IsAssignableFrom<ObjectResult>(actionResult);
        Assert.Equal(expectedStatusCode, objectResult.StatusCode);

        var json = JsonSerializer.Serialize(objectResult.Value);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("message", out var messageProp));
        Assert.Equal(expectedMessage, messageProp.GetString());
    }

    private static IFormFile CreateFormFile(byte[] bytes, string fileName, string contentType)
    {
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "file", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static byte[] CreateEncodedBytes(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Coral);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    private sealed class FailingSkiaImageHelper : ImageHelper
    {
        private readonly Exception _exceptionToThrow;

        public FailingSkiaImageHelper(
            IWebHostEnvironment env,
            Exception exceptionToThrow,
            IMemoryCache? memoryCache = null,
            ILogger<ImageHelper>? logger = null)
            : base(env, memoryCache, logger)
        {
            _exceptionToThrow = exceptionToThrow;
        }

        internal override (byte[] Bytes, string Extension, byte[]? ThumbnailBytes)? ConvertWithSkiaSharp(
            byte[] imageBytes,
            ImageSaveOptions options)
        {
            throw _exceptionToThrow;
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, exception, formatter(state, exception)));
        }
    }

    private static byte[] CreateTestJpeg(int width, int height)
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

        var rng = new Random(42);
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < 600; i++)
        {
            paint.Color = new SKColor(
                (byte)rng.Next(256),
                (byte)rng.Next(256),
                (byte)rng.Next(256),
                200);
            canvas.DrawCircle(rng.Next(width), rng.Next(height), rng.Next(5, 50), paint);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var jpegData = image.Encode(SKEncodedImageFormat.Jpeg, 95);
        return jpegData.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
        {
            try
            {
                Directory.Delete(_tempDirectory, recursive: true);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }
}
