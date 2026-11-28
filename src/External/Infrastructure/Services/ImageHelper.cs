using System.Buffers.Binary;
using System.Text;
using System.Xml;

namespace Infrastructure.Services;

public class ImageHelper : IImageHelper
{
    private const float DefaultWebpQuality = 75f;

    private static readonly Regex DataUrlRegex = new(
        @"^data:(?<mime>[a-z0-9.+-]+/[a-z0-9.+-]+)?(?:;[^;,]+)*;base64,(?<data>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly IReadOnlyDictionary<string, string> SupportedImageMimeTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".apng"] = "image/apng",
            [".avif"] = "image/avif",
            [".bmp"] = "image/bmp",
            [".dng"] = "image/x-adobe-dng",
            [".gif"] = "image/gif",
            [".heic"] = "image/heic",
            [".heif"] = "image/heif",
            [".ico"] = "image/x-icon",
            [".jfif"] = "image/jpeg",
            [".jp2"] = "image/jp2",
            [".jpe"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".jpg"] = "image/jpeg",
            [".jxl"] = "image/jxl",
            [".pjpeg"] = "image/jpeg",
            [".pjp"] = "image/jpeg",
            [".png"] = "image/png",
            [".svg"] = "image/svg+xml",
            [".tif"] = "image/tiff",
            [".tiff"] = "image/tiff",
            [".wbmp"] = "image/vnd.wap.wbmp",
            [".webp"] = "image/webp",
        };

    private static readonly byte[] JxlContainerSignature =
        [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A];

    private static readonly byte[] Jp2Signature =
        [0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0x20, 0x20, 0x0D, 0x0A, 0x87, 0x0A];

    private readonly IWebHostEnvironment _env;

    public ImageHelper(IWebHostEnvironment env)
    {
        _env = env;
    }

    public async Task<string> SaveBase64Image(string dataUrl, string subFolder, string imagePrefix)
    {
        var parsedImage = await ParseBase64ImageAsync(dataUrl);
        if (parsedImage == null)
            return null;

        return await SaveParsedImageAsync(parsedImage, subFolder, imagePrefix);
    }

    private async Task<string> SaveParsedImageAsync(ParsedImage parsedImage, string subFolder, string imagePrefix)
    {
        string folderPath = Path.Combine(_env.ContentRootPath, subFolder);
        if (!Directory.Exists(folderPath))
        {
            Directory.CreateDirectory(folderPath);
        }

        var existingRelativePath = await FindExistingImagePathAsync(
            folderPath,
            subFolder,
            parsedImage.Bytes,
            parsedImage.Hash,
            parsedImage.Extension,
            imagePrefix);

        if (existingRelativePath != null)
            return existingRelativePath;

        var fileName = $"{imagePrefix}-{parsedImage.Hash}{parsedImage.Extension}";
        var filePath = Path.Combine(folderPath, fileName);

        if (!File.Exists(filePath))
        {
            await File.WriteAllBytesAsync(filePath, parsedImage.Bytes);
        }

        // return relative path for the client, e.g. "images/categories/xyz.webp"
        return BuildRelativePath(subFolder, fileName);
    }

    public async Task<string> SaveBase64ImageIfChanged(
        string dataUrl,
        string? existingImageUrl,
        string subFolder,
        string imagePrefix)
    {
        var parsedImage = await ParseBase64ImageAsync(dataUrl);
        if (parsedImage == null)
            return existingImageUrl;

        if (!string.IsNullOrWhiteSpace(existingImageUrl) &&
            await ImageMatchesExistingFileAsync(existingImageUrl, parsedImage.Bytes))
        {
            return existingImageUrl;
        }

        return await SaveParsedImageAsync(parsedImage, subFolder, imagePrefix);
    }


    public Task DeleteImageAsync(string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return Task.CompletedTask;

        var relativePath = imageUrl.TrimStart('/');
        var filePath = Path.GetFullPath(Path.Combine(_env.ContentRootPath, relativePath));
        var contentRootPath = Path.GetFullPath(_env.ContentRootPath);
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var relativeToContentRoot = Path.GetRelativePath(contentRootPath, filePath);

        if (relativeToContentRoot == ".." ||
            relativeToContentRoot.StartsWith($"..{Path.DirectorySeparatorChar}", pathComparison) ||
            Path.IsPathRooted(relativeToContentRoot))
        {
            throw new ArgumentException("Image path must be inside the application content root.", nameof(imageUrl));
        }

        if (File.Exists(filePath))
            File.Delete(filePath);

        return Task.CompletedTask;
    }

    public async Task<string> GetImageBase64(string imageUrl)
    {
        string relativePath = imageUrl.TrimStart('/');
        string filePath = Path.Combine(_env.ContentRootPath, relativePath);

        if (!File.Exists(filePath))
            return null;

        var bytes = await File.ReadAllBytesAsync(filePath);
        var base64 = Convert.ToBase64String(bytes);

        // choose correct mime based on extension
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var mime = SupportedImageMimeTypes.GetValueOrDefault(ext, "application/octet-stream");

        return $"data:{mime};base64,{base64}";
    }

    public async Task<IReadOnlyDictionary<string, string>> GetImagesBase64Async(IEnumerable<string> imageUrls)
    {
        var distinctUrls = imageUrls?
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Distinct()
            .ToList() ?? new List<string>();

        if (distinctUrls.Count == 0)
        {
            return new Dictionary<string, string>();
        }

        var tasks = distinctUrls.Select(async url =>
        {
            var base64 = await GetImageBase64(url);
            return (Url: url, Base64: base64);
        });

        var results = await Task.WhenAll(tasks);

        var dict = new Dictionary<string, string>(distinctUrls.Count);
        foreach (var res in results)
        {
            if (res.Base64 != null)
            {
                dict[res.Url] = res.Base64;
            }
        }

        return dict;
    }

    private static async Task<ParsedImage?> ParseBase64ImageAsync(string dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl))
            return null;

        // data:[mime][;params];base64,xxx
        var match = DataUrlRegex.Match(dataUrl.Trim());

        if (!match.Success)
        {
            throw new ArgumentException(
                "Invalid image data URL. Expected format: data:image/{type};base64,{data}.");
        }

        var mimeType = match.Groups["mime"].Value.Trim().ToLowerInvariant();
        var base64 = match.Groups["data"].Value.Trim();

        // Browsers may report image/jfif, other image/* subtypes, application/octet-stream,
        // or an empty MIME type for extensions like .jfif, .heic, or .avif.
        // Actual binary content is always validated in ConvertToWebpIfNeededAsync.
        if (!IsAllowedDataUrlMimeType(mimeType))
        {
            throw new ArgumentException($"Unsupported image type '{mimeType}'.");
        }

        byte[] imageBytes;
        try
        {
            imageBytes = Convert.FromBase64String(base64);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("Invalid base64 image content.", ex);
        }

        if (imageBytes.Length == 0)
        {
            throw new ArgumentException("Image content cannot be empty.");
        }

        var normalizedImage = await ConvertToWebpIfNeededAsync(imageBytes, mimeType);
        return new ParsedImage(normalizedImage.Bytes, normalizedImage.Extension, ComputeHash(normalizedImage.Bytes));
    }

    private static bool IsAllowedDataUrlMimeType(string mimeType)
    {
        return string.IsNullOrEmpty(mimeType) ||
               mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mimeType, "application/octet-stream", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Normalizes uploaded raster images to lossy WebP to minimize file size. The decoded image
    /// format is inspected from the binary payload rather than trusting the client MIME type.
    /// Valid image formats that SkiaSharp cannot decode natively (such as AVIF, HEIC/HEIF, TIFF,
    /// SVG, JXL, and JP2) are verified by signature/structure and preserved with their real extension.
    /// </summary>
    private static Task<(byte[] Bytes, string Extension)> ConvertToWebpIfNeededAsync(
        byte[] imageBytes,
        string? mimeType = null)
    {
        try
        {
            using var encodedData = SKData.CreateCopy(imageBytes);
            using var codec = SKCodec.Create(encodedData);

            if (codec != null)
            {
                if (codec.EncodedFormat == SKEncodedImageFormat.Webp)
                {
                    return Task.FromResult((imageBytes, ".webp"));
                }

                if (codec.EncodedFormat == SKEncodedImageFormat.Gif && codec.FrameCount > 1)
                {
                    var animatedWebp = TryEncodeAnimatedWebp(codec, DefaultWebpQuality);
                    return Task.FromResult(animatedWebp != null
                        ? (animatedWebp, ".webp")
                        : (imageBytes, ".gif"));
                }

                using var bitmap = DecodeOrientedBitmap(encodedData, codec);
                if (bitmap == null)
                {
                    throw new ArgumentException("The base64 content is not a supported raster image.");
                }

                var webpBytes = EncodeBitmapToLossyWebp(bitmap, DefaultWebpQuality);
                return Task.FromResult((webpBytes, ".webp"));
            }

            var passthroughExtension = TryDetectPassthroughImageExtension(imageBytes, mimeType);
            if (passthroughExtension != null)
            {
                return Task.FromResult((imageBytes, passthroughExtension));
            }

            throw new ArgumentException("The base64 content is not a supported raster image.");
        }
        catch (ArgumentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ArgumentException("The base64 content is not a supported raster image.", ex);
        }
    }

    private static SKBitmap? DecodeOrientedBitmap(SKData encodedData, SKCodec codec)
    {
        SKBitmap? decoded = null;

        using (var image = SKImage.FromEncodedData(encodedData))
        {
            if (image != null)
            {
                decoded = SKBitmap.FromImage(image);
            }
        }

        decoded ??= SKBitmap.Decode(codec);
        if (decoded == null)
        {
            return null;
        }

        if (codec.EncodedOrigin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
        {
            return decoded;
        }

        try
        {
            return ApplyExifOrientation(decoded, codec.EncodedOrigin);
        }
        finally
        {
            decoded.Dispose();
        }
    }

    private static SKBitmap ApplyExifOrientation(SKBitmap source, SKEncodedOrigin origin)
    {
        var swapDimensions = origin is
            SKEncodedOrigin.LeftTop or
            SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or
            SKEncodedOrigin.LeftBottom;

        var destWidth = swapDimensions ? source.Height : source.Width;
        var destHeight = swapDimensions ? source.Width : source.Height;

        var destInfo = new SKImageInfo(destWidth, destHeight, source.ColorType, source.AlphaType);
        var rotated = new SKBitmap(destInfo);

        using var canvas = new SKCanvas(rotated);
        canvas.Clear(SKColors.Transparent);

        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Translate(source.Width, 0);
                canvas.Scale(-1, 1);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.Translate(source.Width, source.Height);
                canvas.RotateDegrees(180);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Translate(0, source.Height);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(source.Height, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(source.Height, source.Width);
                canvas.RotateDegrees(270);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, source.Width);
                canvas.RotateDegrees(270);
                break;
        }

        canvas.DrawBitmap(source, 0, 0, SKSamplingOptions.Default);
        canvas.Flush();

        return rotated;
    }

    private static byte[] EncodeBitmapToLossyWebp(SKBitmap bitmap, float quality)
    {
        var options = new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, quality);

        SKBitmap? converted = null;
        try
        {
            var source = bitmap;
            if (bitmap.ColorType is not (SKColorType.Bgra8888 or SKColorType.Rgba8888))
            {
                converted = bitmap.Copy(SKColorType.Rgba8888);
                if (converted != null)
                {
                    source = converted;
                }
            }

            using var pixmap = source.PeekPixels();
            if (pixmap == null)
            {
                throw new ArgumentException("Failed to read decoded image pixels.");
            }

            using var data = SKWebpEncoder.Encode(pixmap, options);
            if (data == null)
            {
                throw new ArgumentException("Failed to convert image to WebP.");
            }

            return data.ToArray();
        }
        finally
        {
            converted?.Dispose();
        }
    }

    private static byte[]? TryEncodeAnimatedWebp(SKCodec codec, float quality)
    {
        var frameInfos = codec.FrameInfo;
        if (frameInfos == null || frameInfos.Length <= 1)
        {
            return null;
        }

        var decodedBitmaps = new List<SKBitmap>(frameInfos.Length);
        var frames = new SKWebpEncoderFrame[frameInfos.Length];

        try
        {
            var frameImageInfo = new SKImageInfo(
                codec.Info.Width,
                codec.Info.Height,
                SKColorType.Bgra8888,
                SKAlphaType.Premul);

            for (var i = 0; i < frameInfos.Length; i++)
            {
                var frameInfo = frameInfos[i];
                var bitmap = new SKBitmap(frameImageInfo);
                decodedBitmaps.Add(bitmap);

                var requiredFrame = frameInfo.RequiredFrame;
                if (requiredFrame >= 0 && requiredFrame < i)
                {
                    decodedBitmaps[requiredFrame].CopyTo(bitmap);
                }
                else
                {
                    bitmap.Erase(SKColors.Transparent);
                }

                var options = new SKCodecOptions(i, requiredFrame);
                var result = codec.GetPixels(frameImageInfo, bitmap.GetPixels(), options);
                if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                {
                    return null;
                }

                var durationMs = frameInfo.Duration > 0 ? frameInfo.Duration : 100;
                frames[i] = new SKWebpEncoderFrame(bitmap, TimeSpan.FromMilliseconds(durationMs));
            }

            var encoderOptions = new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, quality);
            using var encoded = SKWebpEncoder.EncodeAnimated(frames, encoderOptions);
            return encoded?.ToArray();
        }
        catch
        {
            return null;
        }
        finally
        {
            foreach (var bitmap in decodedBitmaps)
            {
                bitmap.Dispose();
            }
        }
    }

    private static string? TryDetectPassthroughImageExtension(byte[] bytes, string? mimeType)
    {
        var isoBmffExtension = TryDetectIsoBmffImageExtension(bytes);
        if (isoBmffExtension != null)
        {
            return isoBmffExtension;
        }

        if (IsTiff(bytes))
        {
            return ".tiff";
        }

        if (IsJxl(bytes, mimeType))
        {
            return ".jxl";
        }

        if (IsJp2(bytes))
        {
            return ".jp2";
        }

        if (IsValidSvg(bytes))
        {
            return ".svg";
        }

        return null;
    }

    private static string? TryDetectIsoBmffImageExtension(byte[] bytes)
    {
        // ISO BMFF header: [4-byte big-endian box size]["ftyp"][4-byte major brand][4-byte minor version][compatible brands...]
        if (bytes.Length < 12)
        {
            return null;
        }

        if (bytes[4] != (byte)'f' || bytes[5] != (byte)'t' || bytes[6] != (byte)'y' || bytes[7] != (byte)'p')
        {
            return null;
        }

        var boxSize = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0, 4));
        var limit = boxSize >= 12 ? (int)Math.Min(boxSize, (uint)bytes.Length) : Math.Min(bytes.Length, 64);

        var hasAvif = false;
        var hasHeic = false;
        var hasHeif = false;

        void InspectBrand(ReadOnlySpan<byte> brand)
        {
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8))
            {
                hasAvif = true;
            }
            else if (brand.SequenceEqual("heic"u8) ||
                     brand.SequenceEqual("heix"u8) ||
                     brand.SequenceEqual("hevc"u8) ||
                     brand.SequenceEqual("hevx"u8))
            {
                hasHeic = true;
            }
            else if (brand.SequenceEqual("mif1"u8) ||
                     brand.SequenceEqual("msf1"u8) ||
                     brand.SequenceEqual("heif"u8))
            {
                hasHeif = true;
            }
        }

        InspectBrand(bytes.AsSpan(8, 4));

        for (var offset = 16; offset + 4 <= limit; offset += 4)
        {
            InspectBrand(bytes.AsSpan(offset, 4));
        }

        if (hasAvif) return ".avif";
        if (hasHeic) return ".heic";
        if (hasHeif) return ".heif";

        return null;
    }

    private static bool IsTiff(byte[] bytes)
    {
        if (bytes.Length < 4)
        {
            return false;
        }

        return (bytes[0] == 0x49 && bytes[1] == 0x49 && (bytes[2] == 0x2A || bytes[2] == 0x2B) && bytes[3] == 0x00) ||
               (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && (bytes[3] == 0x2A || bytes[3] == 0x2B));
    }

    private static bool IsJxl(byte[] bytes, string? mimeType)
    {
        if (bytes.Length >= JxlContainerSignature.Length &&
            bytes.AsSpan(0, JxlContainerSignature.Length).SequenceEqual(JxlContainerSignature))
        {
            return true;
        }

        return string.Equals(mimeType, "image/jxl", StringComparison.OrdinalIgnoreCase) &&
               bytes.Length >= 2 &&
               bytes[0] == 0xFF &&
               bytes[1] == 0x0A;
    }

    private static bool IsJp2(byte[] bytes)
    {
        return bytes.Length >= Jp2Signature.Length &&
               bytes.AsSpan(0, Jp2Signature.Length).SequenceEqual(Jp2Signature);
    }

    private static bool IsValidSvg(byte[] bytes)
    {
        if (bytes.Length < 5)
        {
            return false;
        }

        // Quick rejection for binary payloads before invoking XML parsing.
        var previewLength = Math.Min(bytes.Length, 512);
        var preview = Encoding.UTF8.GetString(bytes, 0, previewLength).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (!preview.StartsWith("<", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true,
            };

            using var reader = XmlReader.Create(stream, settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    return string.Equals(reader.LocalName, "svg", StringComparison.OrdinalIgnoreCase);
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private async Task<string?> FindExistingImagePathAsync(
        string folderPath,
        string subFolder,
        byte[] imageBytes,
        string hash,
        string extension,
        string imagePrefix)
    {
        var hashFileName = $"{imagePrefix}-{hash}{extension}";
        var hashFilePath = Path.Combine(folderPath, hashFileName);
        if (File.Exists(hashFilePath))
            return BuildRelativePath(subFolder, hashFileName);

        foreach (var filePath in Directory.EnumerateFiles(folderPath))
        {
            if (!SupportedImageMimeTypes.ContainsKey(Path.GetExtension(filePath)))
                continue;

            var existingBytes = await File.ReadAllBytesAsync(filePath);
            if (existingBytes.Length == imageBytes.Length &&
                existingBytes.SequenceEqual(imageBytes))
            {
                return BuildRelativePath(subFolder, Path.GetFileName(filePath));
            }
        }

        return null;
    }

    private async Task<bool> ImageMatchesExistingFileAsync(string existingImageUrl, byte[] imageBytes)
    {
        var relativePath = existingImageUrl.TrimStart('/');
        var filePath = Path.Combine(_env.ContentRootPath, relativePath);

        if (!File.Exists(filePath))
            return false;

        var existingBytes = await File.ReadAllBytesAsync(filePath);
        return existingBytes.Length == imageBytes.Length && existingBytes.SequenceEqual(imageBytes);
    }

    private static string ComputeHash(byte[] bytes)
    {
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha256.ComputeHash(bytes)).ToLowerInvariant();
    }

    private static string BuildRelativePath(string subFolder, string fileName)
    {
        return Path.Combine(subFolder, fileName).Replace("\\", "/");
    }

    private sealed record ParsedImage(byte[] Bytes, string Extension, string Hash);
}
