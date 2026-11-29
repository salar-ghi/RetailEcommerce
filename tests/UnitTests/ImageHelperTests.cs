using Application.Helper;
using Infrastructure.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Moq;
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
        byte[] sourceJpegBytes = CreateTestJpeg(1200, 600);

        var dataUrl = $"data:image/jpeg;base64,{Convert.ToBase64String(sourceJpegBytes)}";
        var relativePath = await _imageHelper.SaveBase64Image(dataUrl, "images/banners", "banner-desktop");

        Assert.EndsWith(".webp", relativePath);
        var fullPath = Path.Combine(_webRootDirectory, relativePath);
        var savedBytes = await File.ReadAllBytesAsync(fullPath);

        using var codec = SKCodec.Create(new MemoryStream(savedBytes));
        Assert.NotNull(codec);
        Assert.Equal(SKEncodedImageFormat.Webp, codec!.EncodedFormat);
        Assert.Equal(1200, codec.Info.Width);
        Assert.Equal(600, codec.Info.Height);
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
