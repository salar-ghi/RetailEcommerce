using System.Diagnostics;
using Application.Common;
using Application.DTOs;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Infrastructure.Services;

public sealed class HomeService : IHomeService
{
    public const int SectionProductCount = 10;
    public const int MaxCarouselSections = 5;
    public const int HomeProductCandidateLimit = 60;
    public const string DigitalCategoryName = "کالای دیجیتال";
    public const string MobileCategoryName = "موبایل";
    public const string PerfumeCategoryName = "عطر و ادکلن";
    public const string DiscountedSectionTitle = "محصولات تخفیف‌دار";
    public const string NewestSectionTitle = "جدیدترین محصولات";

    private const int NewProductDaysWindow = 14;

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

    internal sealed record HomeProductProjectionRow(
        int Id,
        string Name,
        string? BrandName,
        int CategoryId,
        string? PricingStrategy,
        string? WarrantyName,
        int? WarrantyDurationMonths,
        ProductAvailability Availability,
        DateTime CreatedTime,
        string? CoverImage,
        int StockQuantity,
        bool HasStockTrackedBatches,
        IReadOnlyList<ProductBatchPriceSnapshot> Batches);

    internal static IQueryable<HomeProductProjectionRow> BuildHomeProductQuery(AppDbContext db, int limit = HomeProductCandidateLimit)
    {
        return db.Products
            .AsNoTracking()
            .Where(p => !p.IsDeleted && p.IsActive)
            .OrderByDescending(p => p.CreatedTime)
            .ThenByDescending(p => p.Id)
            .Take(limit)
            .Select(p => new HomeProductProjectionRow(
                (int)p.Id,
                p.Name,
                p.Brand != null ? p.Brand.Name : null,
                p.CategoryId,
                p.PricingStrategy,
                p.WarrantyName,
                p.WarrantyDurationMonths,
                p.Availability,
                p.CreatedTime,
                p.Images
                    .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(i => i.IsPrimary)
                    .ThenBy(i => i.Id)
                    .Select(i => i.ImageUrl)
                    .FirstOrDefault(),
                p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0),
                p.Batches.Any(b => !b.IsDeleted && b.Quantity > 0),
                p.Batches
                    .Where(b => !b.IsDeleted)
                    .Select(b => new ProductBatchPriceSnapshot(
                        b.Id,
                        b.SellingPrice,
                        b.CostPrice,
                        b.EffectiveDate,
                        b.CreatedTime,
                        b.Quantity,
                        b.SoldQuantity,
                        b.IsDeleted))
                    .ToList()));
    }

    private async Task<SharedHomeData> FetchSharedHomeDataAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var utcNow = DateTime.UtcNow;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Query 1: Single banner query covering both HOME_TOP and HOME_BOTTOM placements
        var bannerPlacementRows = await db.Set<BannerPlacementMap>()
            .AsNoTracking()
            .Where(m => !m.IsDeleted &&
                        !m.Placement.IsDeleted &&
                        (m.Placement.Code == BannerPageCode.HOME_TOP || m.Placement.Code == BannerPageCode.HOME_BOTTOM) &&
                        !m.Banner.IsDeleted &&
                        m.Banner.IsActive &&
                        (m.Banner.StartDate == null || m.Banner.StartDate <= utcNow) &&
                        (m.Banner.EndDate == null || m.Banner.EndDate >= utcNow))
            .OrderByDescending(m => m.Banner.Priority)
            .ThenByDescending(m => m.Banner.CreatedTime)
            .ThenBy(m => m.Banner.Id)
            .Select(m => new
            {
                m.Banner.Id,
                m.Banner.Name,
                m.Banner.Description,
                m.Banner.Link,
                m.Banner.ImageUrl,
                m.Banner.MobileImageUrl,
                PlacementId = m.Placement.Id,
                PlacementName = m.Placement.Name,
                PlacementCode = m.Placement.Code
            })
            .ToListAsync(ct);

        // Query 2: Single flat category query (zero Products or Brands joins)
        var categoryRows = await db.Categories
            .AsNoTracking()
            .Where(c => !c.IsDeleted)
            .OrderBy(c => c.Name)
            .ThenBy(c => c.Id)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.ParentId,
                c.ImageUrl,
                c.CreatedTime
            })
            .ToListAsync(ct);

        // Query 3: Single slim product query (top 60 newest active products; no ContentBlocks/Description/Reviews)
        var productRows = await BuildHomeProductQuery(db, HomeProductCandidateLimit).ToListAsync(ct);

        // Partition banners in C# memory
        var topBanners = new List<BannerDto>();
        var bottomBanners = new List<BannerDto>();
        var seenTopIds = new HashSet<int>();
        var seenBottomIds = new HashSet<int>();

        foreach (var row in bannerPlacementRows)
        {
            var isTop = row.PlacementCode == BannerPageCode.HOME_TOP;
            var seen = isTop ? seenTopIds : seenBottomIds;
            if (!seen.Add(row.Id))
            {
                continue;
            }

            var dto = new BannerDto
            {
                Id = row.Id,
                Name = row.Name,
                Description = row.Description,
                Link = row.Link ?? string.Empty,
                ImageUrl = row.ImageUrl ?? string.Empty,
                MobileImageUrl = row.MobileImageUrl,
                IsActive = true,
                Placements = new List<PlacementDto>
                {
                    new()
                    {
                        Id = row.PlacementId,
                        Name = row.PlacementName,
                        Code = row.PlacementCode.ToString()
                    }
                }
            };

            if (isTop)
            {
                topBanners.Add(dto);
            }
            else
            {
                bottomBanners.Add(dto);
            }
        }

        // Build category lookup, tree, and counts in C# memory
        var categoryNameById = new Dictionary<int, string>(categoryRows.Count);
        var categoryLookup = new List<CategoryLookupItem>(categoryRows.Count);
        var directProductCounts = new Dictionary<int, int>();

        foreach (var row in productRows)
        {
            directProductCounts[row.CategoryId] = directProductCounts.TryGetValue(row.CategoryId, out var c) ? c + 1 : 1;
        }

        foreach (var cat in categoryRows)
        {
            categoryNameById[cat.Id] = cat.Name;
            categoryLookup.Add(new CategoryLookupItem(
                cat.Id,
                cat.Name,
                null,
                cat.ParentId,
                cat.ImageUrl,
                cat.CreatedTime));
        }

        var categoryTree = BuildCategoryTreeInMemory(categoryRows.Select(c => (c.Id, c.Name, c.ParentId, c.ImageUrl)), directProductCounts);

        // Project slim product cards in C# memory (explicitly nulling ContentBlocks and IntroSummary)
        var newCutoff = utcNow.AddDays(-NewProductDaysWindow);
        var productCards = new List<ProductCardDto>(productRows.Count);

        foreach (var row in productRows)
        {
            var strategy = ProductPricingCalculator.NormalizeStrategy(row.PricingStrategy);
            var resolvedDiscount = ProductPricingCalculator.ResolveDiscount(strategy, row.Batches);
            var resolvedPrice = ProductPricingCalculator.ResolveDisplayPrice(strategy, row.Batches);

            decimal price;
            decimal? discountPrice = null;
            int? discountPercentage = null;

            if (resolvedDiscount is not null)
            {
                price = Math.Round(resolvedDiscount.OriginalPrice, 2, MidpointRounding.AwayFromZero);
                discountPrice = Math.Round(resolvedDiscount.DiscountPrice, 2, MidpointRounding.AwayFromZero);
                discountPercentage = resolvedDiscount.Percentage;
            }
            else
            {
                price = Math.Round(resolvedPrice, 2, MidpointRounding.AwayFromZero);
            }

            var thumbUrl = await ProductCardQueryHelper.ResolveThumbnailUrlAsync(row.CoverImage, _imageHelper);

            productCards.Add(new ProductCardDto
            {
                Id = row.Id,
                Name = row.Name,
                BrandName = row.BrandName,
                CategoryId = row.CategoryId,
                CategoryName = categoryNameById.GetValueOrDefault(row.CategoryId, string.Empty),
                CoverImage = thumbUrl,
                ThumbnailUrl = thumbUrl,
                Price = price,
                DiscountPrice = discountPrice,
                DiscountPercentage = discountPercentage,
                PricingStrategy = strategy,
                WarrantyName = row.WarrantyName,
                WarrantyDurationMonths = row.WarrantyDurationMonths,
                WarrantyLabel = ProductWarrantyHelper.BuildWarrantyLabel(row.WarrantyName, row.WarrantyDurationMonths),
                Rating = 0m,
                ReviewCount = 0,
                StockQuantity = row.StockQuantity,
                IsInStock = ProductStockHelper.ComputeIsInStock(
                    row.Availability,
                    row.StockQuantity,
                    row.HasStockTrackedBatches),
                Availability = FormatAvailability(row.Availability),
                IsNew = row.CreatedTime >= newCutoff,
                CreatedAt = row.CreatedTime,
                HasIntroduction = false,
                IntroSummary = null,
                ContentBlocks = null,
                FilterSpecs = null
            });
        }

        // Partition carousels in C# memory (< 1 ms)
        var carousels = BuildCarouselsInMemory(productCards, categoryLookup, categoryTree);
        var homeCategories = BuildHomeCategories(categoryTree);
        var compactCategoryTree = BuildHomeCategoryTree(categoryTree);

        sw.Stop();
        _logger.LogInformation(
            "Home cache payload built from 3 SQL queries in {ElapsedMs} ms (banners={BannerCount}, categories={CategoryCount}, products={ProductCount}, carousels={CarouselCount}).",
            sw.ElapsedMilliseconds,
            topBanners.Count + bottomBanners.Count,
            categoryRows.Count,
            productCards.Count,
            carousels.Count);

        return new SharedHomeData(
            topBanners,
            bottomBanners,
            carousels,
            homeCategories,
            compactCategoryTree);
    }

    private static IReadOnlyList<HomeProductCarouselDto> BuildCarouselsInMemory(
        IReadOnlyList<ProductCardDto> productCards,
        IReadOnlyList<CategoryLookupItem> categoryLookup,
        IReadOnlyList<CategoryTreeNodeDto> categoryTree)
    {
        if (productCards.Count == 0)
        {
            return Array.Empty<HomeProductCarouselDto>();
        }

        var candidateCarousels = new List<(string Title, string ViewAllLink, string Variant, IReadOnlyList<ProductCardDto> Products)>();

        void TryAddSection(string title, string viewAllLink, string variant, IReadOnlyList<ProductCardDto> cards)
        {
            if (cards.Count == 0)
            {
                return;
            }

            candidateCarousels.Add((title, viewAllLink, variant, cards));
        }

        IReadOnlyList<ProductCardDto> FilterByCategory(string categoryName)
        {
            var (_, categoryIds) = CategorySlugResolver.Resolve(categoryLookup, categoryName);
            if (categoryIds.Count == 0)
            {
                return Array.Empty<ProductCardDto>();
            }

            return productCards
                .Where(p => categoryIds.Contains(p.CategoryId))
                .Take(SectionProductCount)
                .ToList();
        }

        var digitalProducts = FilterByCategory(DigitalCategoryName);
        var mobileProducts = FilterByCategory(MobileCategoryName);
        var discountedProducts = productCards
            .Where(p => p.DiscountPrice is > 0m && p.DiscountPrice.Value < p.Price)
            .OrderByDescending(p => p.DiscountPercentage ?? 0)
            .ThenByDescending(p => p.Id)
            .Take(SectionProductCount)
            .ToList();
        var perfumeProducts = FilterByCategory(PerfumeCategoryName);

        TryAddSection(DigitalCategoryName, CategoryLink(DigitalCategoryName), "default", digitalProducts);
        TryAddSection(MobileCategoryName, CategoryLink(MobileCategoryName), "default", mobileProducts);
        TryAddSection(DiscountedSectionTitle, "/offers", "special", discountedProducts);
        TryAddSection(PerfumeCategoryName, CategoryLink(PerfumeCategoryName), "default", perfumeProducts);

        // Keep one slot reserved for "جدیدترین محصولات" when products exist
        var reservedForNewest = productCards.Count > 0 ? 1 : 0;
        var remainingFallbackSlots = MaxCarouselSections - reservedForNewest - candidateCarousels.Count;

        if (remainingFallbackSlots > 0 && categoryTree.Count > 0)
        {
            var featuredSet = new HashSet<string>(PriorityCategoryNames, StringComparer.OrdinalIgnoreCase);
            var fallbackCategories = SelectFallbackCategories(categoryTree, featuredSet, remainingFallbackSlots);

            foreach (var fallbackCategory in fallbackCategories)
            {
                if (candidateCarousels.Count >= MaxCarouselSections - reservedForNewest)
                {
                    break;
                }

                var descendantIds = CategorySlugResolver.CollectDescendantIds(categoryLookup, fallbackCategory.Id);
                var cards = productCards
                    .Where(p => descendantIds.Contains(p.CategoryId))
                    .Take(SectionProductCount)
                    .ToList();

                TryAddSection(fallbackCategory.Name, CategoryLink(fallbackCategory.Name), "default", cards);
            }
        }

        if (candidateCarousels.Count < MaxCarouselSections)
        {
            var newestCards = productCards.Take(SectionProductCount).ToList();
            TryAddSection(NewestSectionTitle, "/products?sort=newest", "default", newestCards);
        }

        return candidateCarousels
            .Take(MaxCarouselSections)
            .Select((section, index) => new HomeProductCarouselDto(
                Id: index + 1,
                Title: section.Title,
                ViewAllLink: section.ViewAllLink,
                Variant: section.Variant,
                Products: section.Products))
            .ToList();
    }

    private IReadOnlyList<CategoryTreeNodeDto> BuildCategoryTreeInMemory(
        IEnumerable<(int Id, string Name, int? ParentId, string? ImageUrl)> categories,
        IReadOnlyDictionary<int, int> directProductCounts)
    {
        var list = categories.ToList();
        if (list.Count == 0)
        {
            return Array.Empty<CategoryTreeNodeDto>();
        }

        var nodesById = new Dictionary<int, CategoryTreeNodeDto>(list.Count);
        foreach (var cat in list)
        {
            nodesById[cat.Id] = new CategoryTreeNodeDto
            {
                Id = cat.Id,
                Name = cat.Name,
                Slug = CategorySlugResolver.ToSlug(cat.Name),
                ParentId = cat.ParentId,
                Image = ProductCardQueryHelper.NormalizeStoredPath(cat.ImageUrl, _imageHelper) ?? string.Empty,
                DirectProductCount = directProductCounts.TryGetValue(cat.Id, out var count) ? count : 0,
                TotalProductCount = 0,
                Children = new List<CategoryTreeNodeDto>()
            };
        }

        var roots = new List<CategoryTreeNodeDto>();
        foreach (var node in nodesById.Values.OrderBy(n => n.Name).ThenBy(n => n.Id))
        {
            if (node.ParentId.HasValue &&
                node.ParentId.Value != node.Id &&
                nodesById.TryGetValue(node.ParentId.Value, out var parent))
            {
                parent.Children.Add(node);
            }
            else
            {
                roots.Add(node);
            }
        }

        var visiting = new HashSet<int>();
        var computed = new HashSet<int>();

        int ComputeRecursiveTotal(CategoryTreeNodeDto current)
        {
            if (computed.Contains(current.Id))
            {
                return current.TotalProductCount;
            }

            if (!visiting.Add(current.Id))
            {
                return current.DirectProductCount;
            }

            var total = current.DirectProductCount;
            foreach (var child in current.Children)
            {
                total += ComputeRecursiveTotal(child);
            }

            visiting.Remove(current.Id);
            computed.Add(current.Id);
            current.TotalProductCount = total;
            return total;
        }

        foreach (var root in roots)
        {
            ComputeRecursiveTotal(root);
        }

        return roots;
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

    private static string FormatAvailability(ProductAvailability availability) => availability switch
    {
        ProductAvailability.Available => "available",
        ProductAvailability.Unavailable => "unavailable",
        ProductAvailability.Discontinued => "discontinued",
        ProductAvailability.OutOfStock => "outofstock",
        _ => "draft"
    };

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
