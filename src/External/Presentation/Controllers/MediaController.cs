using Presentation.Helpers;

namespace Presentation.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MediaController : ControllerBase
{
    private const long MaxUploadSizeBytes = 10 * 1024 * 1024; // 10 MB

    private readonly IImageHelper _imageHelper;
    private readonly ILogger<MediaController>? _logger;

    public MediaController(
        IImageHelper imageHelper,
        ILogger<MediaController>? logger = null)
    {
        _imageHelper = imageHelper;
        _logger = logger;
    }

    [HttpPost("upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<ActionResult<MediaUploadResponseDto>> Upload(
        [FromForm] MediaUploadFormRequest request,
        [FromQuery(Name = "entityType")] string? queryEntityType = null,
        [FromQuery(Name = "folder")] string? queryFolder = null,
        CancellationToken cancellationToken = default)
    {
        var file = request?.File ?? Request?.Form?.Files.FirstOrDefault();
        if (file == null || file.Length == 0)
        {
            return BadRequest(new { message = "Image file is required." });
        }

        if (file.Length > MaxUploadSizeBytes)
        {
            return BadRequest(new { message = "Image file exceeds the 10 MB size limit." });
        }

        var (subFolder, prefix, options) = ResolveUploadTarget(
            request?.EntityType ?? queryEntityType,
            request?.Folder ?? queryFolder,
            request?.Prefix);

        var (saved, errorResult) = await TrySaveUploadedFileAsync(
            file,
            subFolder,
            prefix,
            options,
            cancellationToken);

        if (errorResult != null)
        {
            return errorResult;
        }

        return Ok(new MediaUploadResponseDto(saved!.Url, saved.ThumbUrl));
    }

    [HttpPost("upload-multiple")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes * 5)]
    public async Task<ActionResult<MediaBatchUploadResponseDto>> UploadMultiple(
        [FromForm] MediaBatchUploadFormRequest request,
        [FromQuery(Name = "entityType")] string? queryEntityType = null,
        [FromQuery(Name = "folder")] string? queryFolder = null,
        CancellationToken cancellationToken = default)
    {
        var files = request?.Files is { Count: > 0 }
            ? request.Files
            : Request?.Form?.Files.ToList() ?? new List<IFormFile>();

        if (files.Count == 0)
        {
            return BadRequest(new { message = "At least one image file is required." });
        }

        var (subFolder, prefix, options) = ResolveUploadTarget(
            request?.EntityType ?? queryEntityType,
            request?.Folder ?? queryFolder,
            request?.Prefix);

        var items = new List<MediaUploadResponseDto>(files.Count);
        foreach (var file in files)
        {
            if (file == null || file.Length == 0)
                continue;

            var (saved, errorResult) = await TrySaveUploadedFileAsync(
                file,
                subFolder,
                prefix,
                options,
                cancellationToken);

            if (errorResult != null)
            {
                return errorResult;
            }

            items.Add(new MediaUploadResponseDto(saved!.Url, saved.ThumbUrl));
        }

        if (items.Count == 0)
        {
            return BadRequest(new { message = "At least one non-empty image file is required." });
        }

        return Ok(new MediaBatchUploadResponseDto(items));
    }

    private async Task<(SavedImageResult? Saved, ActionResult? ErrorResult)> TrySaveUploadedFileAsync(
        IFormFile file,
        string subFolder,
        string prefix,
        ImageSaveOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            var saved = await _imageHelper.SaveUploadedImageAsync(
                file,
                subFolder,
                prefix,
                options,
                cancellationToken);

            return (saved, null);
        }
        catch (ArgumentException ex)
        {
            _logger?.LogWarning(ex, "Invalid media upload for subfolder '{SubFolder}'.", subFolder);
            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? "Invalid image upload."
                : ex.Message;
            return (null, BadRequest(new { message }));
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger?.LogError(ex, "Permission error while saving uploaded media to '{SubFolder}'.", subFolder);
            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? "Permission denied while saving uploaded image."
                : ex.Message;
            return (null, StatusCode(StatusCodes.Status500InternalServerError, new { message }));
        }
        catch (IOException ex)
        {
            _logger?.LogError(ex, "I/O error while saving uploaded media to '{SubFolder}'.", subFolder);
            var message = string.IsNullOrWhiteSpace(ex.Message)
                ? "Failed to write uploaded image to disk."
                : ex.Message;
            return (null, StatusCode(StatusCodes.Status500InternalServerError, new { message }));
        }
    }

    [Authorize]
    [HttpPost("upload-from-url")]
    public async Task<IActionResult> UploadFromUrl(
        [FromBody] UploadMediaFromUrlRequestDto? request,
        [FromServices] IProductUrlImportService importService,
        [FromServices] IUserService userService,
        [FromServices] ICurrentUserService? currentUserService = null,
        CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.ImageUrl))
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = "آدرس تصویر خارجی الزامی است.",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }

        var acceptedPermissions = ResolveRequiredMediaPermissions(request.EntityType, request.Folder);
        var denied = await PermissionAuthorizationHelper.RequireAnyPermissionAsync(
            this,
            userService,
            currentUserService,
            acceptedPermissions);
        if (denied != null)
            return denied;

        try
        {
            var saved = await importService.UploadMediaFromUrlAsync(request, cancellationToken);
            return Ok(new MediaUploadResponseDto(saved.Url, saved.ThumbUrl));
        }
        catch (SsrfValidationException ex)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = ex.Message,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = ex.Message,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }
        catch (HttpRequestException ex)
        {
            var statusCode = ex.StatusCode.HasValue && (int)ex.StatusCode.Value is >= 400 and < 500
                ? StatusCodes.Status400BadRequest
                : StatusCodes.Status502BadGateway;

            return StatusCode(statusCode, new ApiErrorResponse
            {
                StatusCode = statusCode,
                ErrorCode = statusCode == StatusCodes.Status400BadRequest ? ErrorCodes.BadRequest : ErrorCodes.DependencyFailure,
                Message = $"خطا در دانلود تصویر از منبع خارجی: {ex.Message}",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }
    }

    [Authorize]
    [HttpPost("upload-batch-from-urls")]
    public async Task<IActionResult> UploadBatchFromUrls(
        [FromBody] UploadMediaBatchFromUrlsRequestDto? request,
        [FromServices] IProductUrlImportService importService,
        [FromServices] IUserService userService,
        [FromServices] ICurrentUserService? currentUserService = null,
        CancellationToken cancellationToken = default)
    {
        var hasUrls = request is not null &&
                      ((request.Items?.Any(i => i is not null && !string.IsNullOrWhiteSpace(i.ImageUrl)) ?? false) ||
                       (request.ImageUrls?.Any(u => !string.IsNullOrWhiteSpace(u)) ?? false) ||
                       (request.Urls?.Any(u => !string.IsNullOrWhiteSpace(u)) ?? false));

        if (!hasUrls)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = "حداقل یک آدرس تصویر خارجی الزامی است.",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }

        var permissionPairs = new List<(string? EntityType, string? Folder)>
        {
            (request!.EntityType, request.Folder)
        };
        if (request.Items is { Count: > 0 })
        {
            foreach (var item in request.Items)
            {
                if (item is not null && !string.IsNullOrWhiteSpace(item.ImageUrl))
                {
                    permissionPairs.Add((
                        string.IsNullOrWhiteSpace(item.EntityType) ? request.EntityType : item.EntityType,
                        string.IsNullOrWhiteSpace(item.Folder) ? request.Folder : item.Folder));
                }
            }
        }

        foreach (var (entityType, folder) in permissionPairs.Distinct())
        {
            var acceptedPermissions = ResolveRequiredMediaPermissions(entityType, folder);
            var denied = await PermissionAuthorizationHelper.RequireAnyPermissionAsync(
                this,
                userService,
                currentUserService,
                acceptedPermissions);
            if (denied != null)
                return denied;
        }

        try
        {
            var result = await importService.UploadMediaBatchFromUrlsAsync(request, cancellationToken);
            return Ok(result);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = ex.Message,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }
    }

    private static string[] ResolveRequiredMediaPermissions(string? entityType, string? folder)
    {
        var normalizedEntity = entityType?.Trim().ToLowerInvariant() ?? string.Empty;
        var normalizedFolder = folder?.Trim().Replace('\\', '/').Trim('/').ToLowerInvariant() ?? string.Empty;

        if (normalizedEntity is "brand" or "brands" ||
            normalizedFolder is "brand" or "brands" or "images/brands")
        {
            return new[] { PermissionCatalog.CatalogBrandsWrite, PermissionCatalog.CatalogProductsWrite };
        }

        if (normalizedEntity is "category" or "categories" ||
            normalizedFolder is "category" or "categories" or "images/categories")
        {
            return new[] { PermissionCatalog.CatalogCategoriesWrite, PermissionCatalog.CatalogProductsWrite };
        }

        if (normalizedEntity is "banner" or "banners" or "banner-desktop" or "banner-mobile" ||
            normalizedFolder is "banner" or "banners" or "images/banners")
        {
            return new[] { PermissionCatalog.MarketingBannersWrite, PermissionCatalog.CatalogProductsWrite };
        }

        return new[] { PermissionCatalog.CatalogProductsWrite };
    }

    internal static (string SubFolder, string Prefix, ImageSaveOptions Options) ResolveUploadTarget(
        string? entityType,
        string? folder,
        string? customPrefix = null)
    {
        var normalizedEntity = entityType?.Trim().ToLowerInvariant() ?? string.Empty;
        var normalizedFolder = folder?.Trim().Replace('\\', '/').Trim('/').ToLowerInvariant() ?? string.Empty;
        var sanitizedCustomPrefix = SanitizePrefix(customPrefix);

        if (normalizedEntity is "product-introduction" or "introduction" ||
            normalizedFolder is "products/introduction" or "images/products/introduction")
        {
            return (
                "images/products/introduction",
                sanitizedCustomPrefix ?? "product-introduction",
                new ImageSaveOptions(MaxWidth: 1200, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f));
        }

        if (normalizedEntity is "product" or "products" ||
            normalizedFolder is "product" or "products" or "images/products")
        {
            return (
                "images/products",
                sanitizedCustomPrefix ?? "product",
                new ImageSaveOptions(MaxWidth: 1200, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f));
        }

        if (normalizedEntity == "banner-mobile")
        {
            return (
                "images/banners",
                sanitizedCustomPrefix ?? "banner-mobile",
                new ImageSaveOptions(MaxWidth: 800, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f));
        }

        if (normalizedEntity is "banner-desktop" or "banner" or "banners" ||
            normalizedFolder is "banner" or "banners" or "images/banners")
        {
            var bannerPrefix = normalizedEntity == "banner-desktop" ? "banner-desktop" : "banner";
            return (
                "images/banners",
                sanitizedCustomPrefix ?? bannerPrefix,
                new ImageSaveOptions(MaxWidth: 1400, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f));
        }

        if (normalizedEntity is "category" or "categories" ||
            normalizedFolder is "category" or "categories" or "images/categories")
        {
            return (
                "images/categories",
                sanitizedCustomPrefix ?? "category",
                new ImageSaveOptions(MaxWidth: 600, MaxHeight: 600, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f));
        }

        if (normalizedEntity is "brand" or "brands" ||
            normalizedFolder is "brand" or "brands" or "images/brands")
        {
            return (
                "images/brands",
                sanitizedCustomPrefix ?? "brand",
                new ImageSaveOptions(MaxWidth: 600, MaxHeight: 600, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f));
        }

        return (
            "images/misc",
            sanitizedCustomPrefix ?? "media",
            new ImageSaveOptions(MaxWidth: 1400, MaxHeight: 1400, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f));
    }

    private static string? SanitizePrefix(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var chars = value.Trim().ToLowerInvariant()
            .Where(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_')
            .ToArray();

        return chars.Length > 0 ? new string(chars) : null;
    }
}

public sealed class MediaUploadFormRequest
{
    public IFormFile? File { get; set; }
    public string? EntityType { get; set; }
    public string? Folder { get; set; }
    public string? Prefix { get; set; }
}

public sealed class MediaBatchUploadFormRequest
{
    public List<IFormFile>? Files { get; set; }
    public string? EntityType { get; set; }
    public string? Folder { get; set; }
    public string? Prefix { get; set; }
}

public sealed record MediaUploadResponseDto(string Url, string? ThumbUrl = null);

public sealed record MediaBatchUploadResponseDto(IReadOnlyList<MediaUploadResponseDto> Items);
