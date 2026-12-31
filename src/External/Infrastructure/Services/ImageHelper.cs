using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using System.Xml;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.Services;

public class ImageHelper : IImageHelper
{
    private const float DefaultWebpQuality = 78f;
    private const float DefaultThumbnailWebpQuality = 75f;
    private const int DefaultThumbnailMaxSize = 400;
    private const long MaxUploadFileSizeBytes = 10 * 1024 * 1024; // 10 MB
    private static readonly TimeSpan ThumbnailExistenceCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FolderWriteLocks =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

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
    private readonly IMemoryCache? _memoryCache;
    private readonly ILogger<ImageHelper>? _logger;
    private readonly ConcurrentDictionary<string, (bool Exists, DateTimeOffset ExpiresAtUtc)> _thumbnailExistenceCache =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public ImageHelper(
        IWebHostEnvironment env,
        IMemoryCache? memoryCache = null,
        ILogger<ImageHelper>? logger = null)
    {
        _env = env;
        _memoryCache = memoryCache;
        _logger = logger;
    }

    public async Task<string> SaveBase64Image(string dataUrl, string subFolder, string imagePrefix)
    {
        var options = ResolveDefaultOptions(subFolder, imagePrefix);
        var parsedImage = await ParseBase64ImageAsync(dataUrl, options);
        if (parsedImage == null)
            return null!;

        var saved = await SaveParsedImageAsync(parsedImage, subFolder, imagePrefix, options);
        return saved.Url;
    }

    public async Task<string> SaveBase64ImageIfChanged(
        string dataUrl,
        string? existingImageUrl,
        string subFolder,
        string imagePrefix)
    {
        var options = ResolveDefaultOptions(subFolder, imagePrefix);
        var parsedImage = await ParseBase64ImageAsync(dataUrl, options);
        if (parsedImage == null)
            return existingImageUrl!;

        var normalizedExisting = NormalizeMediaPath(existingImageUrl);
        if (!string.IsNullOrWhiteSpace(normalizedExisting) &&
            await ImageMatchesExistingFileAsync(normalizedExisting, parsedImage.Bytes))
        {
            if (options.GenerateThumbnail && parsedImage.ThumbnailBytes != null)
            {
                await EnsureThumbnailFileForExistingAsync(normalizedExisting, parsedImage.ThumbnailBytes);
            }

            return normalizedExisting;
        }

        var saved = await SaveParsedImageAsync(parsedImage, subFolder, imagePrefix, options);
        return saved.Url;
    }

    public async Task<SavedImageResult> SaveUploadedImageAsync(
        IFormFile file,
        string subFolder,
        string imagePrefix,
        ImageSaveOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (file == null || file.Length == 0)
            throw new ArgumentException("Image file cannot be empty.", nameof(file));

        if (file.Length > MaxUploadFileSizeBytes)
            throw new ArgumentException("Image file exceeds the maximum allowed size of 10 MB.", nameof(file));

        await using var memoryStream = new MemoryStream((int)Math.Min(file.Length, MaxUploadFileSizeBytes));
        await file.CopyToAsync(memoryStream, cancellationToken);
        var bytes = memoryStream.ToArray();

        if (bytes.Length == 0)
            throw new ArgumentException("Image file cannot be empty.", nameof(file));

        var effectiveOptions = options ?? ResolveDefaultOptions(subFolder, imagePrefix);
        return await SaveImageBytesAsync(bytes, file.ContentType, subFolder, imagePrefix, effectiveOptions);
    }

    public async Task<SavedImageResult> SaveImageBytesAsync(
        byte[] imageBytes,
        string? mimeType,
        string subFolder,
        string imagePrefix,
        ImageSaveOptions? options = null)
    {
        if (imageBytes == null || imageBytes.Length == 0)
            throw new ArgumentException("Image content cannot be empty.", nameof(imageBytes));

        var effectiveOptions = options ?? ResolveDefaultOptions(subFolder, imagePrefix);
        var normalized = await ConvertToWebpIfNeededAsync(imageBytes, mimeType, effectiveOptions);
        var parsed = new ParsedImage(
            normalized.Bytes,
            normalized.Extension,
            ComputeHash(normalized.Bytes),
            normalized.ThumbnailBytes);

        return await SaveParsedImageAsync(parsed, subFolder, imagePrefix, effectiveOptions);
    }

    public async Task<SavedImageResult?> TrySaveLegacyBase64ImageAsync(
        string? base64OrDataUrl,
        string subFolder,
        string imagePrefix,
        ImageSaveOptions? options = null)
    {
        if (!IsBase64ImagePayload(base64OrDataUrl))
            return null;

        var trimmed = base64OrDataUrl!.Trim();
        var effectiveOptions = options ?? ResolveDefaultOptions(subFolder, imagePrefix);

        if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var parsed = await ParseBase64ImageAsync(trimmed, effectiveOptions);
            if (parsed == null)
                return null;

            return await SaveParsedImageAsync(parsed, subFolder, imagePrefix, effectiveOptions);
        }

        // Legacy raw base64 payload without data: prefix
        var cleaned = Regex.Replace(trimmed, @"\s+", string.Empty);
        byte[] rawBytes;
        try
        {
            rawBytes = Convert.FromBase64String(cleaned);
        }
        catch (FormatException)
        {
            return null;
        }

        if (rawBytes.Length == 0)
            return null;

        return await SaveImageBytesAsync(rawBytes, null, subFolder, imagePrefix, effectiveOptions);
    }

    public bool IsBase64ImagePayload(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var trimmed = value.Trim();
        if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return true;

        // Detect common legacy raw Base64 raster signatures stored without data: URI prefix
        if (trimmed.Length > 64 &&
            (trimmed.StartsWith("/9j/", StringComparison.Ordinal) ||
             trimmed.StartsWith("iVBORw0KGgo", StringComparison.Ordinal) ||
             trimmed.StartsWith("UklGR", StringComparison.Ordinal) ||
             trimmed.StartsWith("R0lGOD", StringComparison.Ordinal)))
        {
            return true;
        }

        return false;
    }

    public string? NormalizeMediaPath(string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return null;

        var trimmed = imageUrl.Trim();
        if (IsBase64ImagePayload(trimmed))
            return null;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absoluteUri) &&
            (absoluteUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             absoluteUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            var uriPath = absoluteUri.AbsolutePath.TrimStart('/');
            if (uriPath.StartsWith("images/", StringComparison.OrdinalIgnoreCase))
            {
                return ValidateSafeRelativePath(uriPath);
            }

            // Preserve valid external URLs untouched
            return trimmed;
        }

        var normalized = trimmed.Replace('\\', '/').TrimStart('/');
        return ValidateSafeRelativePath(normalized);
    }

    public string? GetThumbnailUrl(string? imageUrl)
    {
        var normalized = NormalizeMediaPath(imageUrl);
        if (string.IsNullOrWhiteSpace(normalized))
            return normalized;

        if (Uri.TryCreate(normalized, UriKind.Absolute, out _))
            return normalized;

        var thumbRelativePath = DeriveThumbnailRelativePath(normalized);
        if (thumbRelativePath == null)
            return normalized;

        return DoesThumbnailFileExistCached(thumbRelativePath) ? thumbRelativePath : normalized;
    }

    public async Task<string?> EnsureThumbnailAsync(string? imageUrl, int maxSize = DefaultThumbnailMaxSize)
    {
        var normalized = NormalizeMediaPath(imageUrl);
        if (string.IsNullOrWhiteSpace(normalized) || Uri.TryCreate(normalized, UriKind.Absolute, out _))
            return normalized;

        var thumbRelativePath = DeriveThumbnailRelativePath(normalized);
        if (thumbRelativePath == null)
            return normalized;

        if (TryGetCachedThumbnailExistence(thumbRelativePath, out var cachedExists) && cachedExists)
            return thumbRelativePath;

        var webRoot = GetWebRootPath();
        var thumbFullPath = ResolvePathInsideRoot(webRoot, thumbRelativePath);
        if (File.Exists(thumbFullPath))
        {
            SetCachedThumbnailExistence(thumbRelativePath, true);
            return thumbRelativePath;
        }

        var sourceFullPath = ResolveExistingFilePath(normalized);
        if (sourceFullPath == null)
        {
            SetCachedThumbnailExistence(thumbRelativePath, false);
            return normalized;
        }

        var thumbFolder = Path.GetDirectoryName(thumbFullPath)!;
        Directory.CreateDirectory(thumbFolder);

        var folderLock = FolderWriteLocks.GetOrAdd(thumbFolder, _ => new SemaphoreSlim(1, 1));
        await folderLock.WaitAsync();
        try
        {
            if (File.Exists(thumbFullPath))
            {
                SetCachedThumbnailExistence(thumbRelativePath, true);
                return thumbRelativePath;
            }

            var sourceBytes = await File.ReadAllBytesAsync(sourceFullPath);
            var thumbBytes = TryGenerateThumbnailWebp(sourceBytes, maxSize, DefaultThumbnailWebpQuality);
            if (thumbBytes == null)
                return normalized;

            await WriteFileWithReadablePermissionsAsync(thumbFullPath, thumbBytes);
            SetCachedThumbnailExistence(thumbRelativePath, true);
            return thumbRelativePath;
        }
        finally
        {
            folderLock.Release();
        }
    }

    public Task DeleteImageAsync(string? imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return Task.CompletedTask;

        var relativePath = imageUrl.Trim().Replace('\\', '/').TrimStart('/');
        var webRoot = GetWebRootPath();
        var contentRoot = Path.GetFullPath(_env.ContentRootPath);

        // Validate safety against both roots (throws ArgumentException on path traversal)
        var webFilePath = ResolvePathInsideRoot(webRoot, relativePath);
        var legacyFilePath = ResolvePathInsideRoot(contentRoot, relativePath);

        DeleteFileIfExists(webFilePath);
        DeleteFileIfExists(legacyFilePath);
        SetCachedThumbnailExistence(relativePath, false);

        var thumbRelative = DeriveThumbnailRelativePath(relativePath);
        if (thumbRelative != null)
        {
            DeleteFileIfExists(ResolvePathInsideRoot(webRoot, thumbRelative));
            DeleteFileIfExists(ResolvePathInsideRoot(contentRoot, thumbRelative));
            SetCachedThumbnailExistence(thumbRelative, false);
        }

        return Task.CompletedTask;
    }

    public async Task<string> GetImageBase64(string imageUrl)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return null!;

        var filePath = ResolveExistingFilePath(imageUrl.Trim().Replace('\\', '/').TrimStart('/'));
        if (filePath == null)
            return null!;

        var bytes = await File.ReadAllBytesAsync(filePath);
        var base64 = Convert.ToBase64String(bytes);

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

    private async Task<SavedImageResult> SaveParsedImageAsync(
        ParsedImage parsedImage,
        string subFolder,
        string imagePrefix,
        ImageSaveOptions options)
    {
        var normalizedSubFolder = ValidateSafeRelativePath(subFolder.Replace('\\', '/').Trim('/'));
        var webRoot = GetWebRootPath();
        var folderPath = ResolvePathInsideRoot(webRoot, normalizedSubFolder);
        Directory.CreateDirectory(folderPath);

        // Serialize disk enumeration/writes per target folder so concurrent batch image uploads cannot race.
        var folderLock = FolderWriteLocks.GetOrAdd(folderPath, _ => new SemaphoreSlim(1, 1));
        await folderLock.WaitAsync();
        try
        {
            var existingRelativePath = await FindExistingImagePathAsync(
                folderPath,
                normalizedSubFolder,
                parsedImage.Hash,
                parsedImage.Extension,
                imagePrefix);

            string relativeUrl;
            if (existingRelativePath != null)
            {
                relativeUrl = existingRelativePath;
            }
            else
            {
                var fileName = $"{imagePrefix}-{parsedImage.Hash}{parsedImage.Extension}";
                var filePath = Path.Combine(folderPath, fileName);

                if (!File.Exists(filePath))
                {
                    await WriteFileWithReadablePermissionsAsync(filePath, parsedImage.Bytes);
                }

                relativeUrl = BuildRelativePath(normalizedSubFolder, fileName);
            }

            string? thumbUrl = null;
            if (options.GenerateThumbnail && parsedImage.ThumbnailBytes != null)
            {
                thumbUrl = await EnsureThumbnailFileForExistingAsync(relativeUrl, parsedImage.ThumbnailBytes);
            }

            return new SavedImageResult(relativeUrl, thumbUrl);
        }
        finally
        {
            folderLock.Release();
        }
    }

    private async Task<string?> EnsureThumbnailFileForExistingAsync(string relativeUrl, byte[] thumbnailBytes)
    {
        var thumbRelativePath = DeriveThumbnailRelativePath(relativeUrl);
        if (thumbRelativePath == null)
            return null;

        var webRoot = GetWebRootPath();
        var thumbFullPath = ResolvePathInsideRoot(webRoot, thumbRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(thumbFullPath)!);

        if (!File.Exists(thumbFullPath))
        {
            await WriteFileWithReadablePermissionsAsync(thumbFullPath, thumbnailBytes);
        }

        SetCachedThumbnailExistence(thumbRelativePath, true);
        return thumbRelativePath;
    }

    private bool DoesThumbnailFileExistCached(string thumbRelativePath)
    {
        if (TryGetCachedThumbnailExistence(thumbRelativePath, out var cachedExists))
        {
            return cachedExists;
        }

        var exists = ResolveExistingFilePath(thumbRelativePath) != null;
        SetCachedThumbnailExistence(thumbRelativePath, exists);
        return exists;
    }

    private bool TryGetCachedThumbnailExistence(string relativePath, out bool exists)
    {
        var cacheKey = BuildThumbnailCacheKey(relativePath);
        if (_memoryCache != null)
        {
            if (_memoryCache.TryGetValue<bool>(cacheKey, out exists))
            {
                return true;
            }

            exists = false;
            return false;
        }

        if (_thumbnailExistenceCache.TryGetValue(cacheKey, out var entry))
        {
            if (entry.ExpiresAtUtc > DateTimeOffset.UtcNow)
            {
                exists = entry.Exists;
                return true;
            }

            _thumbnailExistenceCache.TryRemove(cacheKey, out _);
        }

        exists = false;
        return false;
    }

    private void SetCachedThumbnailExistence(string relativePath, bool exists)
    {
        var cacheKey = BuildThumbnailCacheKey(relativePath);
        if (_memoryCache != null)
        {
            _memoryCache.Set(cacheKey, exists, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = ThumbnailExistenceCacheTtl
            });
            return;
        }

        _thumbnailExistenceCache[cacheKey] = (exists, DateTimeOffset.UtcNow.Add(ThumbnailExistenceCacheTtl));
    }

    private string BuildThumbnailCacheKey(string relativePath)
    {
        var webRoot = GetWebRootPath();
        var cleanPath = relativePath.Replace('\\', '/').TrimStart('/');
        return $"img:thumb-exists:{webRoot}:{cleanPath}";
    }

    private string GetWebRootPath()
    {
        if (!string.IsNullOrWhiteSpace(_env.WebRootPath))
        {
            return Path.GetFullPath(_env.WebRootPath);
        }

        return Path.GetFullPath(Path.Combine(_env.ContentRootPath, "wwwroot"));
    }

    private string? ResolveExistingFilePath(string relativePath)
    {
        var cleanPath = relativePath.Replace('\\', '/').TrimStart('/');
        var webRoot = GetWebRootPath();
        try
        {
            var webFullPath = ResolvePathInsideRoot(webRoot, cleanPath);
            if (File.Exists(webFullPath))
                return webFullPath;
        }
        catch (ArgumentException)
        {
            return null;
        }

        var contentRoot = Path.GetFullPath(_env.ContentRootPath);
        try
        {
            var legacyFullPath = ResolvePathInsideRoot(contentRoot, cleanPath);
            if (File.Exists(legacyFullPath))
                return legacyFullPath;
        }
        catch (ArgumentException)
        {
            return null;
        }

        return null;
    }

    private static string ResolvePathInsideRoot(string rootPath, string relativePath)
    {
        var normalizedRoot = Path.GetFullPath(rootPath);
        var combined = Path.GetFullPath(Path.Combine(normalizedRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var relativeToRoot = Path.GetRelativePath(normalizedRoot, combined);

        if (relativeToRoot == ".." ||
            relativeToRoot.StartsWith($"..{Path.DirectorySeparatorChar}", pathComparison) ||
            Path.IsPathRooted(relativeToRoot))
        {
            throw new ArgumentException("Image path must be inside the application media root.", nameof(relativePath));
        }

        return combined;
    }

    private static string ValidateSafeRelativePath(string relativePath)
    {
        var clean = relativePath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(clean))
            throw new ArgumentException("Image path cannot be empty.", nameof(relativePath));

        var segments = clean.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment == ".." || segment == "."))
            throw new ArgumentException("Image path cannot contain directory traversal segments.", nameof(relativePath));

        return string.Join('/', segments);
    }

    private static string? DeriveThumbnailRelativePath(string relativeUrl)
    {
        var normalized = relativeUrl.Replace('\\', '/').TrimStart('/');
        var ext = Path.GetExtension(normalized);
        if (string.IsNullOrEmpty(ext) ||
            string.Equals(ext, ".svg", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(normalized)?.Replace('\\', '/') ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(normalized);
        if (string.IsNullOrWhiteSpace(stem))
            return null;

        if (stem.EndsWith("_thumb", StringComparison.OrdinalIgnoreCase))
            return normalized;

        var thumbFileName = $"{stem}_thumb.webp";
        return string.IsNullOrEmpty(directory) ? thumbFileName : $"{directory}/{thumbFileName}";
    }

    private static void DeleteFileIfExists(string filePath)
    {
        if (File.Exists(filePath))
            File.Delete(filePath);
    }

    private static ImageSaveOptions ResolveDefaultOptions(string subFolder, string imagePrefix)
    {
        var folder = (subFolder ?? string.Empty).Replace('\\', '/').Trim('/').ToLowerInvariant();
        var prefix = (imagePrefix ?? string.Empty).Trim().ToLowerInvariant();

        if (prefix.Contains("mobile"))
            return new ImageSaveOptions(
                MaxWidth: 768,
                MaxHeight: 520,
                GenerateThumbnail: true,
                ThumbnailMaxSize: DefaultThumbnailMaxSize,
                Quality: 75f,
                ThumbnailQuality: DefaultThumbnailWebpQuality);

        if (folder.Contains("banner"))
            return new ImageSaveOptions(
                MaxWidth: 1440,
                MaxHeight: 450,
                GenerateThumbnail: true,
                ThumbnailMaxSize: DefaultThumbnailMaxSize,
                Quality: DefaultWebpQuality,
                ThumbnailQuality: DefaultThumbnailWebpQuality);

        if (folder.Contains("categor"))
            return new ImageSaveOptions(
                MaxWidth: 128,
                MaxHeight: 128,
                GenerateThumbnail: true,
                ThumbnailMaxSize: 128,
                Quality: DefaultWebpQuality,
                ThumbnailQuality: DefaultThumbnailWebpQuality);

        if (folder.Contains("brand"))
            return new ImageSaveOptions(
                MaxWidth: 600,
                MaxHeight: 600,
                GenerateThumbnail: true,
                ThumbnailMaxSize: DefaultThumbnailMaxSize,
                Quality: DefaultWebpQuality,
                ThumbnailQuality: DefaultThumbnailWebpQuality);

        if (folder.Contains("product"))
            return new ImageSaveOptions(
                MaxWidth: 1200,
                MaxHeight: 1200,
                GenerateThumbnail: true,
                ThumbnailMaxSize: DefaultThumbnailMaxSize,
                Quality: DefaultWebpQuality,
                ThumbnailQuality: DefaultThumbnailWebpQuality);

        return new ImageSaveOptions(
            MaxWidth: 1400,
            MaxHeight: 1400,
            GenerateThumbnail: true,
            ThumbnailMaxSize: DefaultThumbnailMaxSize,
            Quality: DefaultWebpQuality,
            ThumbnailQuality: DefaultThumbnailWebpQuality);
    }

    private async Task<ParsedImage?> ParseBase64ImageAsync(string dataUrl, ImageSaveOptions options)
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

        var normalizedImage = await ConvertToWebpIfNeededAsync(imageBytes, mimeType, options);
        return new ParsedImage(
            normalizedImage.Bytes,
            normalizedImage.Extension,
            ComputeHash(normalizedImage.Bytes),
            normalizedImage.ThumbnailBytes);
    }

    private static bool IsAllowedDataUrlMimeType(string mimeType)
    {
        return string.IsNullOrEmpty(mimeType) ||
               mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(mimeType, "application/octet-stream", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Normalizes uploaded raster images to resized lossy WebP (plus an optional 400px thumbnail).
    /// The decoded image format is inspected from the binary payload rather than trusting client MIME types.
    /// Already-encoded WebP payloads within configured max dimensions are preserved without lossy re-encoding.
    /// Valid formats SkiaSharp cannot decode natively (AVIF, HEIC/HEIF, TIFF, SVG, JXL, JP2) are verified
    /// by signature/structure and preserved with their real extension.
    /// </summary>
    private Task<(byte[] Bytes, string Extension, byte[]? ThumbnailBytes)> ConvertToWebpIfNeededAsync(
        byte[] imageBytes,
        string? mimeType,
        ImageSaveOptions options)
    {
        try
        {
            var skiaResult = ConvertWithSkiaSharp(imageBytes, options);
            if (skiaResult.HasValue)
            {
                return Task.FromResult(skiaResult.Value);
            }

            var passthroughExtension = TryDetectPassthroughImageExtension(imageBytes, mimeType);
            if (passthroughExtension != null)
            {
                return Task.FromResult((imageBytes, passthroughExtension, (byte[]?)null));
            }

            throw new ArgumentException("The image content is not a supported raster image.");
        }
        catch (ArgumentException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(
                ex,
                "SkiaSharp image processing failed (mimeType: {MimeType}, size: {ByteCount} bytes). Attempting magic-byte fallback.",
                mimeType,
                imageBytes.Length);

            var fallbackExtension = TryDetectFallbackImageExtension(imageBytes, mimeType);
            if (fallbackExtension != null)
            {
                return Task.FromResult((imageBytes, fallbackExtension, (byte[]?)null));
            }

            throw;
        }
    }

    internal virtual (byte[] Bytes, string Extension, byte[]? ThumbnailBytes)? ConvertWithSkiaSharp(
        byte[] imageBytes,
        ImageSaveOptions options)
    {
        var quality = options.Quality > 0 ? options.Quality : DefaultWebpQuality;
        var thumbQuality = options.ThumbnailQuality > 0 ? options.ThumbnailQuality : DefaultThumbnailWebpQuality;
        var thumbMaxSize = options.ThumbnailMaxSize > 0 ? options.ThumbnailMaxSize : DefaultThumbnailMaxSize;

        using var encodedData = SKData.CreateCopy(imageBytes);
        using var codec = SKCodec.Create(encodedData);
        if (codec == null)
        {
            return null;
        }

        if (codec.EncodedFormat == SKEncodedImageFormat.Webp)
        {
            var exceedsMaxDimensions =
                (options.MaxWidth.HasValue && codec.Info.Width > options.MaxWidth.Value) ||
                (options.MaxHeight.HasValue && codec.Info.Height > options.MaxHeight.Value);

            if (!exceedsMaxDimensions)
            {
                byte[]? thumbBytes = null;
                if (options.GenerateThumbnail)
                {
                    thumbBytes = codec.Info.Width <= thumbMaxSize && codec.Info.Height <= thumbMaxSize
                        ? imageBytes
                        : TryGenerateThumbnailFromDecoded(encodedData, codec, thumbMaxSize, thumbQuality) ?? imageBytes;
                }

                return (imageBytes, ".webp", thumbBytes);
            }

            using var oversizedWebp = DecodeOrientedBitmap(encodedData, codec);
            if (oversizedWebp == null)
            {
                return (imageBytes, ".webp", options.GenerateThumbnail ? imageBytes : null);
            }

            var resizedMain = EncodeResizedBitmapToWebp(oversizedWebp, options.MaxWidth, options.MaxHeight, quality);
            var resizedThumb = options.GenerateThumbnail
                ? EncodeResizedBitmapToWebp(oversizedWebp, thumbMaxSize, thumbMaxSize, thumbQuality)
                : null;

            return (resizedMain, ".webp", resizedThumb);
        }

        if (codec.EncodedFormat == SKEncodedImageFormat.Gif && codec.FrameCount > 1)
        {
            var animatedWebp = TryEncodeAnimatedWebp(codec, quality);
            var firstFrameThumb = options.GenerateThumbnail
                ? TryGenerateThumbnailFromDecoded(encodedData, codec, thumbMaxSize, thumbQuality)
                : null;
            return animatedWebp != null
                ? (animatedWebp, ".webp", firstFrameThumb)
                : (imageBytes, ".gif", firstFrameThumb);
        }

        using var bitmap = DecodeOrientedBitmap(encodedData, codec);
        if (bitmap == null)
        {
            throw new ArgumentException("The image content is not a supported raster image.");
        }

        var webpBytes = EncodeResizedBitmapToWebp(bitmap, options.MaxWidth, options.MaxHeight, quality);
        var thumbnailBytes = options.GenerateThumbnail
            ? (bitmap.Width <= thumbMaxSize && bitmap.Height <= thumbMaxSize
                ? (Math.Abs(quality - thumbQuality) < 0.01f
                    ? webpBytes
                    : EncodeResizedBitmapToWebp(bitmap, thumbMaxSize, thumbMaxSize, thumbQuality))
                : EncodeResizedBitmapToWebp(bitmap, thumbMaxSize, thumbMaxSize, thumbQuality))
            : null;

        return (webpBytes, ".webp", thumbnailBytes);
    }

    private byte[]? TryGenerateThumbnailWebp(byte[] sourceBytes, int maxSize, float quality)
    {
        try
        {
            using var encodedData = SKData.CreateCopy(sourceBytes);
            using var codec = SKCodec.Create(encodedData);
            if (codec == null)
                return null;

            if (codec.EncodedFormat == SKEncodedImageFormat.Webp &&
                codec.Info.Width <= maxSize &&
                codec.Info.Height <= maxSize)
            {
                return sourceBytes;
            }

            return TryGenerateThumbnailFromDecoded(encodedData, codec, maxSize, quality);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "SkiaSharp thumbnail generation failed ({ByteCount} bytes).", sourceBytes.Length);
            return null;
        }
    }

    private static byte[]? TryGenerateThumbnailFromDecoded(SKData encodedData, SKCodec codec, int maxSize, float quality)
    {
        using var bitmap = DecodeOrientedBitmap(encodedData, codec);
        if (bitmap == null)
            return null;

        return EncodeResizedBitmapToWebp(bitmap, maxSize, maxSize, quality);
    }

    private static byte[] EncodeResizedBitmapToWebp(SKBitmap source, int? maxWidth, int? maxHeight, float quality)
    {
        var needsResize =
            (maxWidth.HasValue && source.Width > maxWidth.Value) ||
            (maxHeight.HasValue && source.Height > maxHeight.Value);

        if (!needsResize)
        {
            return EncodeBitmapToLossyWebp(source, quality);
        }

        var widthRatio = maxWidth.HasValue ? (double)maxWidth.Value / source.Width : 1.0;
        var heightRatio = maxHeight.HasValue ? (double)maxHeight.Value / source.Height : 1.0;
        var ratio = Math.Min(1.0, Math.Min(widthRatio, heightRatio));

        var targetWidth = Math.Max(1, (int)Math.Round(source.Width * ratio));
        var targetHeight = Math.Max(1, (int)Math.Round(source.Height * ratio));

        var targetInfo = new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var resized = new SKBitmap(targetInfo);
        using (var canvas = new SKCanvas(resized))
        {
            canvas.Clear(SKColors.Transparent);
            using var skImage = SKImage.FromBitmap(source);
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            canvas.DrawImage(skImage, new SKRect(0, 0, targetWidth, targetHeight), sampling);
            canvas.Flush();
        }

        return EncodeBitmapToLossyWebp(resized, quality);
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
                throw new InvalidOperationException("Failed to read decoded image pixels.");
            }

            using var data = SKWebpEncoder.Encode(pixmap, options);
            if (data == null)
            {
                throw new InvalidOperationException("Failed to convert image to WebP.");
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

    internal static string? TryDetectMagicByteImageExtension(ReadOnlySpan<byte> bytes)
    {
        // WebP: RIFF....WEBP
        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' &&
            bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' &&
            bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' &&
            bytes[9] == (byte)'E' &&
            bytes[10] == (byte)'B' &&
            bytes[11] == (byte)'P')
        {
            return ".webp";
        }

        // JPEG: FF D8 FF
        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF &&
            bytes[1] == 0xD8 &&
            bytes[2] == 0xFF)
        {
            return ".jpg";
        }

        // PNG: 89 50 4E 47
        if (bytes.Length >= 4 &&
            bytes[0] == 0x89 &&
            bytes[1] == 0x50 &&
            bytes[2] == 0x4E &&
            bytes[3] == 0x47)
        {
            return ".png";
        }

        // GIF: GIF87a / GIF89a
        if (bytes.Length >= 6 &&
            bytes[0] == (byte)'G' &&
            bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' &&
            bytes[3] == (byte)'8' &&
            (bytes[4] == (byte)'7' || bytes[4] == (byte)'9') &&
            bytes[5] == (byte)'a')
        {
            return ".gif";
        }

        return null;
    }

    private static string? TryDetectFallbackImageExtension(byte[] bytes, string? mimeType)
    {
        return TryDetectMagicByteImageExtension(bytes) ??
               TryDetectPassthroughImageExtension(bytes, mimeType);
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

    private Task<string?> FindExistingImagePathAsync(
        string folderPath,
        string subFolder,
        string hash,
        string extension,
        string imagePrefix)
    {
        var hashFileName = $"{imagePrefix}-{hash}{extension}";
        var hashFilePath = Path.Combine(folderPath, hashFileName);
        var result = File.Exists(hashFilePath)
            ? BuildRelativePath(subFolder, hashFileName)
            : null;
        return Task.FromResult(result);
    }

    private async Task<bool> ImageMatchesExistingFileAsync(string existingImageUrl, byte[] imageBytes)
    {
        var filePath = ResolveExistingFilePath(existingImageUrl);
        if (filePath == null)
            return false;

        var existingBytes = await File.ReadAllBytesAsync(filePath);
        return existingBytes.Length == imageBytes.Length && existingBytes.SequenceEqual(imageBytes);
    }

    private static string ComputeHash(byte[] bytes)
    {
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha256.ComputeHash(bytes)).ToLowerInvariant();
    }

    private static async Task WriteFileWithReadablePermissionsAsync(string filePath, byte[] bytes)
    {
        await File.WriteAllBytesAsync(filePath, bytes);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                filePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }
    }

    private static string BuildRelativePath(string subFolder, string fileName)
    {
        return Path.Combine(subFolder, fileName).Replace("\\", "/");
    }

    private sealed record ParsedImage(byte[] Bytes, string Extension, string Hash, byte[]? ThumbnailBytes);
}
