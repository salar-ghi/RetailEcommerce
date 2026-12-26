namespace Infrastructure.Persistence;

public sealed record MediaMigrationReport(
    int LegacyFilesCopied,
    int ThumbnailsGenerated,
    int DatabaseRecordsConverted);

/// <summary>
/// Idempotent startup migration that:
/// 1) Copies any legacy media files from &lt;ContentRoot&gt;/images/ into &lt;WebRoot&gt;/images/
///    so they are served by static-file middleware with immutable caching.
/// 2) Generates missing 400px _thumb.webp files for stored product images.
/// 3) Converts any existing Base64 image blobs stored in Banners, Categories, Brands,
///    ProductImages, and ProductContentBlocks into .webp files under wwwroot/images/{entity}/
///    and replaces the DB column with the clean relative path.
/// </summary>
public class MediaStorageMigrationService
{
    private readonly AppDbContext _dbContext;
    private readonly IImageHelper _imageHelper;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<MediaStorageMigrationService> _logger;
    private readonly IConfiguration? _configuration;

    public MediaStorageMigrationService(
        AppDbContext dbContext,
        IImageHelper imageHelper,
        IWebHostEnvironment env,
        ILogger<MediaStorageMigrationService> logger,
        IConfiguration? configuration = null)
    {
        _dbContext = dbContext;
        _imageHelper = imageHelper;
        _env = env;
        _logger = logger;
        _configuration = configuration;
    }

    public bool IsRunOnStartupEnabled => _configuration?.GetValue<bool>("MediaMigration:RunOnStartup") ?? false;

    public async Task<MediaMigrationReport> MigrateAsync(CancellationToken cancellationToken = default)
    {
        var copiedFiles = CopyLegacyImagesToWebRoot(cancellationToken);
        var convertedRecords = await ConvertDatabaseBase64BlobsAsync(cancellationToken);
        var thumbnailsGenerated = await GenerateMissingProductThumbnailsAsync(cancellationToken);

        if (copiedFiles > 0 || convertedRecords > 0 || thumbnailsGenerated > 0)
        {
            _logger.LogInformation(
                "Media storage migration completed: {CopiedFiles} legacy files copied to wwwroot/images, {ConvertedRecords} database Base64/path entries converted to WebP files, {ThumbnailsGenerated} 400px thumbnails generated.",
                copiedFiles,
                convertedRecords,
                thumbnailsGenerated);
        }

        return new MediaMigrationReport(copiedFiles, thumbnailsGenerated, convertedRecords);
    }

    private int CopyLegacyImagesToWebRoot(CancellationToken cancellationToken)
    {
        var contentRoot = Path.GetFullPath(_env.ContentRootPath);
        var webRoot = !string.IsNullOrWhiteSpace(_env.WebRootPath)
            ? Path.GetFullPath(_env.WebRootPath)
            : Path.GetFullPath(Path.Combine(contentRoot, "wwwroot"));

        var legacyImagesRoot = Path.Combine(contentRoot, "images");
        var webImagesRoot = Path.Combine(webRoot, "images");

        Directory.CreateDirectory(webImagesRoot);

        if (!Directory.Exists(legacyImagesRoot))
            return 0;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(Path.GetFullPath(legacyImagesRoot), Path.GetFullPath(webImagesRoot), comparison))
            return 0;

        var copiedCount = 0;
        foreach (var sourceFile in Directory.EnumerateFiles(legacyImagesRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relative = Path.GetRelativePath(legacyImagesRoot, sourceFile);
            var targetFile = Path.Combine(webImagesRoot, relative);
            if (File.Exists(targetFile))
                continue;

            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            File.Copy(sourceFile, targetFile, overwrite: false);
            copiedCount++;
        }

        return copiedCount;
    }

    private async Task<int> ConvertDatabaseBase64BlobsAsync(CancellationToken cancellationToken)
    {
        var converted = 0;

        // AppDbContext defaults to QueryTrackingBehavior.NoTracking, so migration updates MUST use AsTracking().
        // Only fetch rows that contain Base64 blobs or unnormalized paths rather than downloading entire tables.
        var banners = await _dbContext.Banners
            .AsTracking()
            .Where(b =>
                (b.ImageUrl != null && b.ImageUrl != "" &&
                 (b.ImageUrl.Contains("data:") || b.ImageUrl.StartsWith("/") || b.ImageUrl.Contains("\\") || b.ImageUrl.Length > 260 || !b.ImageUrl.Contains("."))) ||
                (b.MobileImageUrl != null && b.MobileImageUrl != "" &&
                 (b.MobileImageUrl.Contains("data:") || b.MobileImageUrl.StartsWith("/") || b.MobileImageUrl.Contains("\\") || b.MobileImageUrl.Length > 260 || !b.MobileImageUrl.Contains("."))))
            .ToListAsync(cancellationToken);

        foreach (var banner in banners)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var migratedDesktop = await TryConvertValueAsync(
                banner.ImageUrl,
                "images/banners",
                "banner-desktop");
            if (migratedDesktop != null && !string.Equals(migratedDesktop, banner.ImageUrl, StringComparison.Ordinal))
            {
                banner.ImageUrl = migratedDesktop;
                converted++;
            }

            var migratedMobile = await TryConvertValueAsync(
                banner.MobileImageUrl,
                "images/banners",
                "banner-mobile");
            if (migratedMobile != null && !string.Equals(migratedMobile, banner.MobileImageUrl, StringComparison.Ordinal))
            {
                banner.MobileImageUrl = migratedMobile;
                converted++;
            }
        }

        var categories = await _dbContext.Categories
            .AsTracking()
            .Where(c => c.ImageUrl != null && c.ImageUrl != "" &&
                        (c.ImageUrl.Contains("data:") || c.ImageUrl.StartsWith("/") || c.ImageUrl.Contains("\\") || c.ImageUrl.Length > 260 || !c.ImageUrl.Contains(".")))
            .ToListAsync(cancellationToken);

        foreach (var category in categories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var migrated = await TryConvertValueAsync(
                category.ImageUrl,
                "images/categories",
                "category");
            if (migrated != null && !string.Equals(migrated, category.ImageUrl, StringComparison.Ordinal))
            {
                category.ImageUrl = migrated;
                converted++;
            }
        }

        var brands = await _dbContext.Brands
            .AsTracking()
            .Where(b => b.ImageUrl != null && b.ImageUrl != "" &&
                        (b.ImageUrl.Contains("data:") || b.ImageUrl.StartsWith("/") || b.ImageUrl.Contains("\\") || b.ImageUrl.Length > 260 || !b.ImageUrl.Contains(".")))
            .ToListAsync(cancellationToken);

        foreach (var brand in brands)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var migrated = await TryConvertValueAsync(
                brand.ImageUrl,
                "images/brands",
                "brand");
            if (migrated != null && !string.Equals(migrated, brand.ImageUrl, StringComparison.Ordinal))
            {
                brand.ImageUrl = migrated;
                converted++;
            }
        }

        var productImages = await _dbContext.ProductImages
            .AsTracking()
            .Where(pi => pi.ImageUrl != null && pi.ImageUrl != "" &&
                         (pi.ImageUrl.Contains("data:") || pi.ImageUrl.StartsWith("/") || pi.ImageUrl.Contains("\\") || pi.ImageUrl.Length > 260 || !pi.ImageUrl.Contains(".")))
            .ToListAsync(cancellationToken);

        foreach (var productImage in productImages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var migrated = await TryConvertValueAsync(
                productImage.ImageUrl,
                "images/products",
                "product");
            if (migrated != null && !string.Equals(migrated, productImage.ImageUrl, StringComparison.Ordinal))
            {
                productImage.ImageUrl = migrated;
                converted++;
            }
        }

        var contentBlocks = await _dbContext.ProductContentBlocks
            .AsTracking()
            .Where(block => block.ImageUrl != null && block.ImageUrl != "" &&
                            (block.ImageUrl.Contains("data:") || block.ImageUrl.StartsWith("/") || block.ImageUrl.Contains("\\") || block.ImageUrl.Length > 260 || !block.ImageUrl.Contains(".")))
            .ToListAsync(cancellationToken);

        foreach (var block in contentBlocks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var migrated = await TryConvertValueAsync(
                block.ImageUrl,
                "images/products/introduction",
                "product-introduction");
            if (migrated != null && !string.Equals(migrated, block.ImageUrl, StringComparison.Ordinal))
            {
                block.ImageUrl = migrated;
                converted++;
            }
        }

        if (converted > 0)
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        return converted;
    }

    private async Task<int> GenerateMissingProductThumbnailsAsync(CancellationToken cancellationToken)
    {
        var generated = 0;

        var productImageUrls = await _dbContext.ProductImages
            .AsNoTracking()
            .Where(img => img.ImageUrl != null && img.ImageUrl != "")
            .Select(img => img.ImageUrl!)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var url in productImageUrls)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_imageHelper.IsBase64ImagePayload(url))
                continue;

            var beforeThumb = _imageHelper.GetThumbnailUrl(url);
            var afterThumb = await _imageHelper.EnsureThumbnailAsync(url, maxSize: 400);

            if (!string.IsNullOrWhiteSpace(afterThumb) &&
                !string.Equals(beforeThumb, afterThumb, StringComparison.OrdinalIgnoreCase))
            {
                generated++;
            }
        }

        return generated;
    }

    private async Task<string?> TryConvertValueAsync(string? value, string subFolder, string imagePrefix)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (_imageHelper.IsBase64ImagePayload(value))
        {
            try
            {
                var saved = await _imageHelper.TrySaveLegacyBase64ImageAsync(value, subFolder, imagePrefix);
                return saved?.Url;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Skipping invalid Base64 image blob during media migration for prefix '{Prefix}'.", imagePrefix);
                return null;
            }
        }

        // Also normalize leading slashes or backslashes in existing stored paths
        var normalized = _imageHelper.NormalizeMediaPath(value);
        return !string.IsNullOrWhiteSpace(normalized) && !string.Equals(normalized, value, StringComparison.Ordinal)
            ? normalized
            : null;
    }
}
