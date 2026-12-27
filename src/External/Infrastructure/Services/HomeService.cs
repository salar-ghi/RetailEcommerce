using Application.Common;
using Application.DTOs;
using Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Infrastructure.Services;

public sealed class HomeService : IHomeService
{
    public const int SectionProductCount = 10;
    public const int MaxCarouselSections = 5;
    public const string DigitalCategoryName = "کالای دیجیتال";
    public const string MobileCategoryName = "موبایل";
    public const string PerfumeCategoryName = "عطر و ادکلن";
    public const string DiscountedSectionTitle = "محصولات تخفیف‌دار";
    public const string NewestSectionTitle = "جدیدترین محصولات";

    private const int MaxConcurrentDbScopes = 4;

    private static readonly string[] PriorityCategoryNames =
    [
        DigitalCategoryName,
        MobileCategoryName,
        PerfumeCategoryName
    ];

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IImageHelper _imageHelper;
    private readonly IHomeCacheService? _homeCacheService;
    private readonly ILogger<HomeService> _logger;

    public HomeService(
        IServiceScopeFactory scopeFactory,
        IImageHelper imageHelper,
        IHomeCacheService? homeCacheService = null,
        ILogger<HomeService>? logger = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _imageHelper = imageHelper ?? throw new ArgumentNullException(nameof(imageHelper));
        _homeCacheService = homeCacheService;
        _logger = logger ?? NullLogger<HomeService>.Instance;
    }

    public async Task<HomeIndexDto> BuildHomeIndexAsync(string device, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var normalizedDevice = _homeCacheService?.NormalizeDevice(device)
            ?? (string.Equals(device?.Trim(), "mobile", StringComparison.OrdinalIgnoreCase) ? "mobile" : "desktop");

        var shared = await FetchSharedHomeDataAsync(ct);
        return BuildHomeDto(shared, normalizedDevice);
    }

    public async Task<(HomeIndexDto Desktop, HomeIndexDto Mobile)> BuildHomeSnapshotsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var shared = await FetchSharedHomeDataAsync(ct);

        return (
            BuildHomeDto(shared, "desktop"),
            BuildHomeDto(shared, "mobile"));
    }

    private sealed record SharedHomeData(
        IReadOnlyList<BannerDto> TopBanners,
        IReadOnlyList<BannerDto> BottomBanners,
        IReadOnlyList<HomeProductCarouselDto> ProductCarousels,
        IReadOnlyList<HomeCategoryDto> Categories,
        IReadOnlyList<HomeCategoryTreeNodeDto> CategoryTree);

    private async Task<SharedHomeData> FetchSharedHomeDataAsync(CancellationToken ct)
    {
        var runInParallel = CanRunScopesInParallel();

        IReadOnlyList<BannerDto> topBanners = Array.Empty<BannerDto>();
        IReadOnlyList<BannerDto> bottomBanners = Array.Empty<BannerDto>();
        IReadOnlyList<CategoryTreeNodeDto> categoryTree = Array.Empty<CategoryTreeNodeDto>();
        IReadOnlyList<ProductCardDto> digitalProducts = Array.Empty<ProductCardDto>();
        IReadOnlyList<ProductCardDto> mobileProducts = Array.Empty<ProductCardDto>();
        IReadOnlyList<ProductCardDto> discountedProducts = Array.Empty<ProductCardDto>();
        IReadOnlyList<ProductCardDto> perfumeProducts = Array.Empty<ProductCardDto>();
        IReadOnlyList<ProductCardDto> newestProducts = Array.Empty<ProductCardDto>();

        var tasks = new List<Func<Task>>
        {
            async () => topBanners = (await ExecuteInScopeAsync(
                sp => sp.GetRequiredService<IBannerService>().GetByPlacementAsync(BannerPageCode.HOME_TOP), ct)).ToList(),
            async () => bottomBanners = (await ExecuteInScopeAsync(
                sp => sp.GetRequiredService<IBannerService>().GetByPlacementAsync(BannerPageCode.HOME_BOTTOM), ct)).ToList(),
            async () => categoryTree = await ExecuteInScopeAsync(async sp =>
            {
                var catService = sp.GetService<CategoryService>();
                return catService == null
                    ? (IReadOnlyList<CategoryTreeNodeDto>)Array.Empty<CategoryTreeNodeDto>()
                    : await catService.GetCategoryTreeAsync();
            }, ct),
            async () => digitalProducts = await ExecuteInScopeAsync(
                sp => sp.GetRequiredService<IProductService>().GetHomeCategoryProductCardsSlimAsync(DigitalCategoryName, SectionProductCount), ct),
            async () => mobileProducts = await ExecuteInScopeAsync(
                sp => sp.GetRequiredService<IProductService>().GetHomeCategoryProductCardsSlimAsync(MobileCategoryName, SectionProductCount, orderByNewest: true), ct),
            async () => discountedProducts = await ExecuteInScopeAsync(
                sp => sp.GetRequiredService<IProductService>().GetHomeDiscountedProductCardsSlimAsync(SectionProductCount), ct),
            async () => perfumeProducts = await ExecuteInScopeAsync(
                sp => sp.GetRequiredService<IProductService>().GetHomeCategoryProductCardsSlimAsync(PerfumeCategoryName, SectionProductCount), ct),
            async () => newestProducts = await ExecuteInScopeAsync(
                sp => sp.GetRequiredService<IProductService>().GetHomeNewestProductCardsSlimAsync(SectionProductCount), ct)
        };

        await RunWorkItemsAsync(tasks, runInParallel, ct);

        var candidateCarousels = new List<(string Title, string ViewAllLink, string Variant, IReadOnlyList<ProductCardDto> Products)>();

        void TryAddSection(string title, string viewAllLink, string variant, IReadOnlyList<ProductCardDto> cards)
        {
            if (cards.Count == 0)
            {
                return;
            }

            candidateCarousels.Add((title, viewAllLink, variant, SanitizeSummaryCards(cards)));
        }

        TryAddSection(DigitalCategoryName, CategoryLink(DigitalCategoryName), "default", digitalProducts);
        TryAddSection(MobileCategoryName, CategoryLink(MobileCategoryName), "default", mobileProducts);
        TryAddSection(DiscountedSectionTitle, "/offers", "special", discountedProducts);
        TryAddSection(PerfumeCategoryName, CategoryLink(PerfumeCategoryName), "default", perfumeProducts);

        // If any priority category was empty/missing, dynamically promote top active categories that have products
        // while keeping a slot reserved for the "newest" carousel when products exist.
        var reservedForNewest = newestProducts.Count > 0 ? 1 : 0;
        var remainingFallbackSlots = MaxCarouselSections - reservedForNewest - candidateCarousels.Count;

        if (remainingFallbackSlots > 0 && categoryTree.Count > 0)
        {
            var featuredSet = new HashSet<string>(PriorityCategoryNames, StringComparer.OrdinalIgnoreCase);
            var fallbackCategories = SelectFallbackCategories(categoryTree, featuredSet, remainingFallbackSlots);

            if (fallbackCategories.Count > 0)
            {
                var fallbackResults = new (CategoryTreeNodeDto Category, IReadOnlyList<ProductCardDto> Cards)[fallbackCategories.Count];
                var fallbackTasks = new List<Func<Task>>(fallbackCategories.Count);

                for (var i = 0; i < fallbackCategories.Count; i++)
                {
                    var index = i;
                    var category = fallbackCategories[index];
                    fallbackTasks.Add(async () =>
                    {
                        var cards = await ExecuteInScopeAsync(
                            sp => sp.GetRequiredService<IProductService>().GetHomeCategoryProductCardsSlimAsync(
                                category.Name,
                                SectionProductCount,
                                orderByNewest: true),
                            ct);
                        fallbackResults[index] = (category, cards);
                    });
                }

                await RunWorkItemsAsync(fallbackTasks, runInParallel, ct);

                foreach (var (category, cards) in fallbackResults)
                {
                    if (candidateCarousels.Count >= MaxCarouselSections - reservedForNewest)
                    {
                        break;
                    }

                    TryAddSection(category.Name, CategoryLink(category.Name), "default", cards);
                }
            }
        }

        if (newestProducts.Count > 0 && candidateCarousels.Count < MaxCarouselSections)
        {
            TryAddSection(NewestSectionTitle, "/products?sort=newest", "default", newestProducts);
        }

        var carousels = candidateCarousels
            .Take(MaxCarouselSections)
            .Select((section, index) => new HomeProductCarouselDto(
                Id: index + 1,
                Title: section.Title,
                ViewAllLink: section.ViewAllLink,
                Variant: section.Variant,
                Products: section.Products))
            .ToList();

        var homeCategories = BuildHomeCategories(categoryTree);
        var compactCategoryTree = BuildHomeCategoryTree(categoryTree);

        return new SharedHomeData(
            topBanners,
            bottomBanners,
            carousels,
            homeCategories,
            compactCategoryTree);
    }

    private HomeIndexDto BuildHomeDto(SharedHomeData shared, string normalizedDevice)
    {
        return new HomeIndexDto(
            HeroBanners: SelectBannersForDevice(shared.TopBanners, normalizedDevice, _imageHelper),
            PromoBanners: SelectBannersForDevice(shared.BottomBanners, normalizedDevice, _imageHelper),
            ProductCarousels: shared.ProductCarousels,
            Categories: shared.Categories,
            CategoryTree: shared.CategoryTree);
    }

    public static IReadOnlyList<HomeBannerDto> SelectBannersForDevice(
        IEnumerable<BannerDto> banners,
        string normalizedDevice,
        IImageHelper imageHelper)
    {
        var isMobile = string.Equals(normalizedDevice, "mobile", StringComparison.OrdinalIgnoreCase);
        var result = new List<HomeBannerDto>();

        foreach (var banner in banners)
        {
            var desktopPath = ProductCardQueryHelper.NormalizeStoredPath(banner.ImageUrl, imageHelper);
            var mobilePath = ProductCardQueryHelper.NormalizeStoredPath(banner.MobileImageUrl, imageHelper);

            var artworkUrl = isMobile
                ? (!string.IsNullOrWhiteSpace(mobilePath) ? mobilePath : desktopPath)
                : (!string.IsNullOrWhiteSpace(desktopPath) ? desktopPath : mobilePath);

            if (string.IsNullOrWhiteSpace(artworkUrl))
            {
                continue;
            }

            var mimeType = ResolveMimeType(artworkUrl);

            result.Add(new HomeBannerDto(
                Id: banner.Id,
                Title: banner.Name,
                Description: banner.Description,
                Link: string.IsNullOrWhiteSpace(banner.Link) ? "/" : banner.Link,
                ImageBase64: null,
                ImageUrl: artworkUrl,
                MimeType: mimeType,
                Position: banner.Placements.FirstOrDefault()?.Code,
                BackgroundColor: null,
                MobileImageBase64: null,
                MobileImageUrl: isMobile ? artworkUrl : null,
                DesktopImageUrl: isMobile ? null : artworkUrl,
                Device: normalizedDevice));
        }

        return result;
    }

    private IReadOnlyList<HomeCategoryDto> BuildHomeCategories(IReadOnlyList<CategoryTreeNodeDto> categoryTree)
    {
        if (categoryTree.Count == 0)
        {
            return Array.Empty<HomeCategoryDto>();
        }

        return categoryTree
            .Where(c => !c.ParentId.HasValue)
            .OrderByDescending(c => c.TotalProductCount > 0 ? 1 : 0)
            .ThenByDescending(c => c.TotalProductCount)
            .ThenBy(c => c.Id)
            .Select(c =>
            {
                var normalizedImage = ProductCardQueryHelper.NormalizeStoredPath(c.Image, _imageHelper);
                var thumbnailUrl = string.IsNullOrWhiteSpace(normalizedImage)
                    ? null
                    : _imageHelper.GetThumbnailUrl(normalizedImage) ?? normalizedImage;

                return new HomeCategoryDto(
                    Id: c.Id,
                    Name: c.Name,
                    Slug: string.IsNullOrWhiteSpace(c.Slug) ? CategorySlugResolver.ToSlug(c.Name) : c.Slug,
                    Image: normalizedImage,
                    ThumbnailUrl: thumbnailUrl,
                    ProductCount: c.TotalProductCount);
            })
            .ToList();
    }

    private static IReadOnlyList<HomeCategoryTreeNodeDto> BuildHomeCategoryTree(
        IReadOnlyList<CategoryTreeNodeDto> categoryTree)
    {
        if (categoryTree.Count == 0)
        {
            return Array.Empty<HomeCategoryTreeNodeDto>();
        }

        return categoryTree
            .Select(MapCategoryTreeNode)
            .ToList();
    }

    private static HomeCategoryTreeNodeDto MapCategoryTreeNode(CategoryTreeNodeDto node)
    {
        var slug = string.IsNullOrWhiteSpace(node.Slug)
            ? CategorySlugResolver.ToSlug(node.Name)
            : node.Slug;

        IReadOnlyList<HomeCategoryTreeNodeDto> children = node.Children.Count == 0
            ? Array.Empty<HomeCategoryTreeNodeDto>()
            : node.Children.Select(MapCategoryTreeNode).ToList();

        return new HomeCategoryTreeNodeDto(
            Id: node.Id,
            Name: node.Name,
            Slug: slug,
            ParentId: node.ParentId,
            TotalProductCount: node.TotalProductCount,
            Children: children);
    }

    private static List<CategoryTreeNodeDto> SelectFallbackCategories(
        IReadOnlyList<CategoryTreeNodeDto> categoryTree,
        HashSet<string> excludedNames,
        int maxCount)
    {
        var selected = categoryTree
            .Where(c => !c.ParentId.HasValue && c.TotalProductCount > 0 && !IsExcludedCategory(c.Name, excludedNames))
            .OrderByDescending(c => c.TotalProductCount)
            .ThenBy(c => c.Id)
            .Take(maxCount)
            .ToList();

        if (selected.Count >= maxCount)
        {
            return selected;
        }

        var selectedIds = selected.Select(c => c.Id).ToHashSet();
        var flattened = new List<CategoryTreeNodeDto>();
        CollectAllNodes(categoryTree, flattened);

        foreach (var node in flattened
            .Where(n => n.DirectProductCount > 0 &&
                        !selectedIds.Contains(n.Id) &&
                        !IsExcludedCategory(n.Name, excludedNames))
            .OrderByDescending(n => n.DirectProductCount)
            .ThenBy(n => n.Id))
        {
            selected.Add(node);
            selectedIds.Add(node.Id);
            if (selected.Count >= maxCount)
            {
                break;
            }
        }

        return selected;
    }

    private static void CollectAllNodes(IEnumerable<CategoryTreeNodeDto> nodes, List<CategoryTreeNodeDto> destination)
    {
        foreach (var node in nodes)
        {
            destination.Add(node);
            if (node.Children.Count > 0)
            {
                CollectAllNodes(node.Children, destination);
            }
        }
    }

    private static bool IsExcludedCategory(string? name, HashSet<string> excludedNames)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return true;
        }

        return excludedNames.Contains(name.Trim());
    }

    private static IReadOnlyList<ProductCardDto> SanitizeSummaryCards(IReadOnlyList<ProductCardDto> cards)
    {
        foreach (var card in cards)
        {
            card.ContentBlocks = null;
            card.ThumbnailUrl ??= card.CoverImage;
        }

        return cards;
    }

    private bool CanRunScopesInParallel()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            if (db == null)
            {
                return true;
            }

            if (db.Database.IsSqlServer())
            {
                return true;
            }

            var providerName = db.Database.ProviderName ?? string.Empty;
            if (providerName.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
            {
                var connStr = db.Database.GetConnectionString() ?? string.Empty;
                // A single shared in-memory SqliteConnection is not thread-safe for concurrent commands.
                if (connStr.Contains(":memory:", StringComparison.OrdinalIgnoreCase) &&
                    !connStr.Contains("cache=shared", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Falling back to parallel execution check default.");
            return true;
        }
    }

    private async Task<T> ExecuteInScopeAsync<T>(Func<IServiceProvider, Task<T>> operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var scope = _scopeFactory.CreateScope();
        return await operation(scope.ServiceProvider);
    }

    private static async Task RunWorkItemsAsync(
        IReadOnlyList<Func<Task>> workItems,
        bool runInParallel,
        CancellationToken ct)
    {
        if (workItems.Count == 0)
        {
            return;
        }

        if (!runInParallel)
        {
            foreach (var item in workItems)
            {
                ct.ThrowIfCancellationRequested();
                await item();
            }

            return;
        }

        using var throttle = new SemaphoreSlim(MaxConcurrentDbScopes, MaxConcurrentDbScopes);
        await Task.WhenAll(workItems.Select(async item =>
        {
            await throttle.WaitAsync(ct);
            try
            {
                await item();
            }
            finally
            {
                throttle.Release();
            }
        }));
    }

    private static string ResolveMimeType(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "image/webp";

        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".webp" => "image/webp",
            ".png" => "image/png",
            ".jpg" or ".jpeg" or ".jfif" => "image/jpeg",
            ".avif" => "image/avif",
            ".svg" => "image/svg+xml",
            ".gif" => "image/gif",
            _ => "image/webp"
        };
    }

    private static string CategoryLink(string categoryName)
    {
        return $"/category/{Uri.EscapeDataString(categoryName)}";
    }
}
