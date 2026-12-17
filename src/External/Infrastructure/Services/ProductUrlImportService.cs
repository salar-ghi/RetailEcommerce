using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Application.Common;
using Application.DTOs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

public sealed class ProductUrlImportService : IProductUrlImportService
{
    public const int MaxHtmlBytes = 5 * 1024 * 1024;  // 5 MB
    public const int MaxJsonBytes = 8 * 1024 * 1024;  // 8 MB
    public const int MaxImageBytes = 10 * 1024 * 1024; // 10 MB
    public static readonly TimeSpan ImportCacheDuration = TimeSpan.FromMinutes(30);

    private static readonly Regex DigikalaProductIdRegex = new(
        @"dkp-(?<id>\d{1,20})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DigitsOnlyRegex = new(
        @"^\d{1,20}$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedPlatforms = new(StringComparer.OrdinalIgnoreCase)
    {
        "digikala",
        "torob",
        "basalam",
        "tecnolife",
        "generic"
    };

    private readonly ISafeExternalHttpClient _externalHttpClient;
    private readonly IImageHelper _imageHelper;
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<ProductUrlImportService>? _logger;

    public ProductUrlImportService(
        ISafeExternalHttpClient externalHttpClient,
        IImageHelper imageHelper,
        IMemoryCache memoryCache,
        ILogger<ProductUrlImportService>? logger = null)
    {
        _externalHttpClient = externalHttpClient ?? throw new ArgumentNullException(nameof(externalHttpClient));
        _imageHelper = imageHelper ?? throw new ArgumentNullException(nameof(imageHelper));
        _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
        _logger = logger;
    }

    public async Task<ImportProductFromUrlResponseDto> ImportFromUrlAsync(
        ImportProductFromUrlRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sourceUri = SafeExternalUrlValidator.ValidateUrl(request.Url);
        var platform = ResolvePlatform(request.Platform, sourceUri);
        var externalProductId = ResolveExternalProductId(platform, request.ExternalProductId, sourceUri);
        var externalVariantId = string.IsNullOrWhiteSpace(request.ExternalVariantId)
            ? TryExtractQueryParam(sourceUri, "variant_id")
            : request.ExternalVariantId.Trim();

        Uri fetchUri;
        int maxBytes;
        string acceptHeader;

        if (platform == "digikala" && !string.IsNullOrEmpty(externalProductId))
        {
            fetchUri = new Uri($"https://api.digikala.com/v2/product/{externalProductId}/");
            maxBytes = MaxJsonBytes;
            acceptHeader = "application/json, text/plain;q=0.8";
        }
        else
        {
            fetchUri = StripFragment(sourceUri);
            maxBytes = MaxHtmlBytes;
            acceptHeader = "application/json, text/html, application/xhtml+xml;q=0.9";
        }

        var normalizedCacheUrl = NormalizeUrlForCacheKey(fetchUri);
        var cacheKey = BuildCacheKey(normalizedCacheUrl);

        if (TryBuildClientSuppliedResponse(
                request,
                platform,
                externalProductId,
                externalVariantId,
                out var clientSuppliedResult))
        {
            _memoryCache.Set(cacheKey, clientSuppliedResult, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = ImportCacheDuration
            });
            return clientSuppliedResult;
        }

        if (_memoryCache.TryGetValue<ImportProductFromUrlResponseDto>(cacheKey, out var cached) && cached is not null)
        {
            return string.Equals(cached.ExternalVariantId, externalVariantId, StringComparison.Ordinal)
                ? cached
                : cached with { ExternalVariantId = externalVariantId };
        }

        SafeExternalHttpResponse response;
        try
        {
            response = await _externalHttpClient.GetAsync(
                fetchUri,
                maxBytes,
                acceptHeader,
                cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            _logger?.LogWarning(
                ex,
                "External product URL fetch failed for platform {Platform} ({FetchUri}) with status {StatusCode}.",
                platform,
                fetchUri,
                ex.StatusCode);

            if (ex.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                throw new HttpRequestException(
                    $"سایت مقصد ({fetchUri.DnsSafeHost}) دسترسی خودکار از سمت سرور را محدود کرده است (کد {(int)ex.StatusCode.Value}). لطفاً از ارسال مستقیم JSON/HTML صفحه محصول یا ثبت دستی استفاده کنید.",
                    ex,
                    ex.StatusCode);
            }

            if (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                throw new HttpRequestException(
                    $"محصول یا صفحه مورد نظر در سایت مقصد ({fetchUri.DnsSafeHost}) یافت نشد (کد {(int)ex.StatusCode.Value}).",
                    ex,
                    ex.StatusCode);
            }

            if (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new HttpRequestException(
                    $"سایت مقصد ({fetchUri.DnsSafeHost}) به‌دلیل محدودیت نرخ درخواست پاسخ نداد (کد ۴۲۹). لطفاً کمی بعد دوباره تلاش کنید.",
                    ex,
                    ex.StatusCode);
            }

            throw;
        }

        var (contentType, payload) = ParseFetchedPayload(platform, response);
        var result = new ImportProductFromUrlResponseDto
        {
            Platform = platform,
            ContentType = contentType,
            RawPayload = payload,
            ExternalProductId = externalProductId,
            ExternalVariantId = externalVariantId
        };

        _memoryCache.Set(cacheKey, result, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ImportCacheDuration
        });

        return result;
    }

    private static bool TryBuildClientSuppliedResponse(
        ImportProductFromUrlRequestDto request,
        string platform,
        string? externalProductId,
        string? externalVariantId,
        out ImportProductFromUrlResponseDto result)
    {
        result = null!;

        if (request.RawPayload is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } jsonPayload)
        {
            var rawJsonText = jsonPayload.GetRawText();
            if (Encoding.UTF8.GetByteCount(rawJsonText) > MaxJsonBytes)
                throw new ArgumentException("حجم JSON ارسالی بیش از سقف مجاز (۸ مگابایت) است.");

            result = new ImportProductFromUrlResponseDto
            {
                Platform = platform,
                ContentType = "application/json",
                RawPayload = jsonPayload.Clone(),
                ExternalProductId = externalProductId,
                ExternalVariantId = externalVariantId
            };
            return true;
        }

        if (!string.IsNullOrWhiteSpace(request.RawHtml))
        {
            var rawBytes = Encoding.UTF8.GetBytes(request.RawHtml.Trim());
            if (rawBytes.Length > MaxHtmlBytes)
                throw new ArgumentException("حجم محتوای ارسالی بیش از سقف مجاز (۵ مگابایت) است.");

            var (contentType, payload) = ParseFetchedPayload(
                platform,
                new SafeExternalHttpResponse(HttpStatusCode.OK, "text/html", rawBytes, new Uri("https://client-supplied.invalid/")));

            result = new ImportProductFromUrlResponseDto
            {
                Platform = platform,
                ContentType = contentType,
                RawPayload = payload,
                ExternalProductId = externalProductId,
                ExternalVariantId = externalVariantId
            };
            return true;
        }

        return false;
    }

    public async Task<SavedImageResult> UploadMediaFromUrlAsync(
        UploadMediaFromUrlRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var imageUri = SafeExternalUrlValidator.ValidateUrl(request.ImageUrl);
        var (subFolder, prefix, saveOptions) = ResolveRemoteMediaTarget(request.EntityType, request.Folder);

        var response = await _externalHttpClient.GetAsync(
            imageUri,
            MaxImageBytes,
            "image/webp,image/avif,image/apng,image/*,*/*;q=0.8",
            cancellationToken);

        if (response.BodyBytes.Length == 0)
            throw new ArgumentException("فایل تصویر دریافت‌شده از آدرس خارجی خالی است.");

        ValidateImageContentTypeHeader(response.ContentType);
        var verifiedMimeType = DetectAllowedRemoteImageFormat(response.BodyBytes);

        return await _imageHelper.SaveImageBytesAsync(
            response.BodyBytes,
            verifiedMimeType,
            subFolder,
            prefix,
            saveOptions);
    }

    public string BuildCacheKey(string normalizedUrl)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes((normalizedUrl ?? string.Empty).Trim()));
        return $"catalog:url-import:{Convert.ToHexString(hashBytes).ToLowerInvariant()}";
    }

    public static string DetectAllowedRemoteImageFormat(ReadOnlySpan<byte> bytes)
    {
        // JPEG: FF D8 FF
        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF &&
            bytes[1] == 0xD8 &&
            bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 &&
            bytes[1] == 0x50 &&
            bytes[2] == 0x4E &&
            bytes[3] == 0x47 &&
            bytes[4] == 0x0D &&
            bytes[5] == 0x0A &&
            bytes[6] == 0x1A &&
            bytes[7] == 0x0A)
        {
            return "image/png";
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
            return "image/gif";
        }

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
            return "image/webp";
        }

        // AVIF: ISO-BMFF ftyp box with major or compatible brand 'avif' or 'avis'
        if (IsAvifMagicBytes(bytes))
        {
            return "image/avif";
        }

        throw new ArgumentException(
            "فرمت باینری تصویر پشتیبانی نمی‌شود. فقط فرمت‌های JPEG، PNG، WebP، AVIF و GIF مجاز هستند.");
    }

    private static bool IsAvifMagicBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12)
            return false;

        if (bytes[4] != (byte)'f' || bytes[5] != (byte)'t' || bytes[6] != (byte)'y' || bytes[7] != (byte)'p')
            return false;

        var boxSize = BinaryPrimitives.ReadUInt32BigEndian(bytes[..4]);
        var inspectEnd = boxSize >= 16 && boxSize <= bytes.Length
            ? (int)Math.Min(boxSize, 64u)
            : Math.Min(bytes.Length, 32);

        if (MatchesAvifBrand(bytes.Slice(8, 4)))
            return true;

        for (var offset = 16; offset + 4 <= inspectEnd; offset += 4)
        {
            if (MatchesAvifBrand(bytes.Slice(offset, 4)))
                return true;
        }

        return false;
    }

    private static bool MatchesAvifBrand(ReadOnlySpan<byte> brand) =>
        brand.Length == 4 &&
        brand[0] == (byte)'a' &&
        brand[1] == (byte)'v' &&
        brand[2] == (byte)'i' &&
        (brand[3] == (byte)'f' || brand[3] == (byte)'s');

    private static void ValidateImageContentTypeHeader(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return;

        var normalized = contentType.Trim().ToLowerInvariant();
        if (normalized == "image/svg+xml" ||
            normalized.StartsWith("text/", StringComparison.Ordinal) ||
            normalized is "application/json" or "application/javascript" or "application/xml" or "application/xhtml+xml")
        {
            throw new ArgumentException($"نوع محتوای بازگشتی '{normalized}' یک تصویر رستر مجاز نیست.");
        }
    }

    private static (string SubFolder, string Prefix, ImageSaveOptions Options) ResolveRemoteMediaTarget(
        string? entityType,
        string? folder)
    {
        var normalizedEntity = entityType?.Trim().ToLowerInvariant() ?? "product";
        var normalizedFolder = folder?.Trim().Replace('\\', '/').Trim('/').ToLowerInvariant() ?? string.Empty;

        if (!string.IsNullOrEmpty(normalizedFolder) &&
            normalizedFolder is not (
                "product" or "products" or "images/products" or
                "products/introduction" or "images/products/introduction" or
                "brand" or "brands" or "images/brands" or
                "category" or "categories" or "images/categories" or
                "banner" or "banners" or "images/banners"))
        {
            throw new ArgumentException("مسیر پوشه ذخیره‌سازی رسانه مجاز نیست.");
        }

        if (normalizedEntity is "product-introduction" or "introduction" ||
            normalizedFolder is "products/introduction" or "images/products/introduction")
        {
            return (
                "images/products/introduction",
                "product-introduction",
                new ImageSaveOptions(MaxWidth: 1200, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        if (normalizedEntity is "brand" or "brands" ||
            normalizedFolder is "brand" or "brands" or "images/brands")
        {
            return (
                "images/brands",
                "brand",
                new ImageSaveOptions(MaxWidth: 400, MaxHeight: 400, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        if (normalizedEntity is "category" or "categories" ||
            normalizedFolder is "category" or "categories" or "images/categories")
        {
            return (
                "images/categories",
                "category",
                new ImageSaveOptions(MaxWidth: 400, MaxHeight: 400, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        if (normalizedEntity is "banner" or "banners" or "banner-desktop" or "banner-mobile" ||
            normalizedFolder is "banner" or "banners" or "images/banners")
        {
            var maxW = normalizedEntity == "banner-mobile" ? 900 : 1600;
            var maxH = normalizedEntity == "banner-mobile" ? 900 : 1200;
            return (
                "images/banners",
                normalizedEntity == "banner-mobile" ? "banner-mobile" : "banner",
                new ImageSaveOptions(MaxWidth: maxW, MaxHeight: maxH, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        if (normalizedEntity is "product" or "products" or "")
        {
            return (
                "images/products",
                "product",
                new ImageSaveOptions(MaxWidth: 1200, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        throw new ArgumentException($"نوع موجودیت رسانه '{entityType}' مجاز نیست.");
    }

    private static string ResolvePlatform(string? requestedPlatform, Uri uri)
    {
        if (!string.IsNullOrWhiteSpace(requestedPlatform))
        {
            var candidate = requestedPlatform.Trim().ToLowerInvariant();
            if (!AllowedPlatforms.Contains(candidate))
                throw new ArgumentException($"پلتفرم '{requestedPlatform}' پشتیبانی نمی‌شود.");

            if (candidate != "generic")
                return candidate;
        }

        var host = uri.DnsSafeHost.ToLowerInvariant();
        if (host == "digikala.com" || host.EndsWith(".digikala.com", StringComparison.Ordinal))
            return "digikala";
        if (host == "torob.com" || host.EndsWith(".torob.com", StringComparison.Ordinal))
            return "torob";
        if (host == "basalam.com" || host.EndsWith(".basalam.com", StringComparison.Ordinal))
            return "basalam";
        if (host == "tecnolife.ir" || host.EndsWith(".tecnolife.ir", StringComparison.Ordinal) ||
            host == "tecnolife.com" || host.EndsWith(".tecnolife.com", StringComparison.Ordinal))
            return "tecnolife";

        return "generic";
    }

    private static string? ResolveExternalProductId(string platform, string? explicitId, Uri sourceUri)
    {
        if (!string.IsNullOrWhiteSpace(explicitId))
        {
            var cleaned = explicitId.Trim();
            if (cleaned.StartsWith("dkp-", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned[4..];

            if (platform == "digikala")
            {
                if (!DigitsOnlyRegex.IsMatch(cleaned))
                    throw new ArgumentException("شناسه محصول دیجی‌کالا باید صرفاً عددی باشد.");
                return cleaned;
            }

            return cleaned;
        }

        if (platform == "digikala")
        {
            var match = DigikalaProductIdRegex.Match(Uri.UnescapeDataString(sourceUri.AbsolutePath));
            if (match.Success)
                return match.Groups["id"].Value;
        }

        return null;
    }

    private static string? TryExtractQueryParam(Uri uri, string key)
    {
        if (string.IsNullOrWhiteSpace(uri.Query))
            return null;

        var query = uri.Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && string.Equals(Uri.UnescapeDataString(kv[0]), key, StringComparison.OrdinalIgnoreCase))
            {
                var val = Uri.UnescapeDataString(kv[1]).Trim();
                return string.IsNullOrEmpty(val) ? null : val;
            }
        }

        return null;
    }

    private static (string ContentType, object Payload) ParseFetchedPayload(
        string platform,
        SafeExternalHttpResponse response)
    {
        var isJsonHeader = response.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase);
        var looksLikeJson = response.BodyBytes.Length > 0 && FirstNonWhitespaceByte(response.BodyBytes) is (byte)'{' or (byte)'[';

        if (isJsonHeader || (platform == "digikala" && looksLikeJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(response.BodyBytes);
                return ("application/json", doc.RootElement.Clone());
            }
            catch (JsonException) when (!isJsonHeader)
            {
                // Fall back to HTML/text decoding when content wasn't actually JSON
            }
            catch (JsonException ex)
            {
                throw new HttpRequestException("پاسخ JSON دریافتی از سرور مقصد معتبر نیست.", ex);
            }
        }

        var text = DecodeUtf8WithoutBom(response.BodyBytes);
        var effectiveContentType = string.IsNullOrWhiteSpace(response.ContentType)
            ? "text/html"
            : response.ContentType;

        return (effectiveContentType, text);
    }

    private static byte FirstNonWhitespaceByte(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            if (b is 0xEF && i + 2 < bytes.Length && bytes[i + 1] == 0xBB && bytes[i + 2] == 0xBF)
            {
                i += 2;
                continue;
            }

            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                return b;
        }

        return 0;
    }

    private static string DecodeUtf8WithoutBom(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        return Encoding.UTF8.GetString(bytes);
    }

    private static Uri StripFragment(Uri uri)
    {
        var builder = new UriBuilder(uri) { Fragment = string.Empty };
        return builder.Uri;
    }

    private static string NormalizeUrlForCacheKey(Uri uri)
    {
        var builder = new UriBuilder(uri)
        {
            Scheme = uri.Scheme.ToLowerInvariant(),
            Host = uri.DnsSafeHost.ToLowerInvariant(),
            Fragment = string.Empty
        };

        if ((builder.Scheme == "http" && builder.Port == 80) ||
            (builder.Scheme == "https" && builder.Port == 443))
        {
            builder.Port = -1;
        }

        return builder.Uri.AbsoluteUri;
    }
}
