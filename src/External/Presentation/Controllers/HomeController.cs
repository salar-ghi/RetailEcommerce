namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class HomeController : ControllerBase
{
    private const int SectionProductCount = 10;
    private const string DigitalCategoryName = "کالای دیجیتال";
    private const string MobileCategoryName = "موبایل";
    private const string PerfumeCategoryName = "عطر و ادکلن";

    private readonly IBannerService _bannerService;
    private readonly IProductService _productService;
    private readonly IHomeCacheService _homeCacheService;
    private readonly IImageHelper _imageHelper;

    public HomeController(
        IBannerService bannerService,
        IProductService productService,
        IHomeCacheService homeCacheService,
        IImageHelper imageHelper)
    {
        _bannerService = bannerService;
        _productService = productService;
        _homeCacheService = homeCacheService;
        _imageHelper = imageHelper;
    }

    [HttpGet("Index")]
    public async Task<ActionResult<HomeIndexDto>> Index([FromQuery] string? device = null)
    {
        var normalizedDevice = _homeCacheService.NormalizeDevice(device);

        if (_homeCacheService.TryGet<HomeIndexDto>(normalizedDevice, out var cached) && cached is not null)
        {
            return Ok(cached);
        }

        // These service calls share the request-scoped UnitOfWork/DbContext, so they must not
        // run in parallel. EF Core DbContext instances are not thread-safe and will throw
        // if a second query starts before the previous query has completed.
        var topBanners = await _bannerService.GetByPlacementAsync(BannerPageCode.HOME_TOP);
        var bottomBanners = await _bannerService.GetByPlacementAsync(BannerPageCode.HOME_BOTTOM);
        var digitalProducts = await _productService.GetHomeCategoryProductsAsync(DigitalCategoryName, SectionProductCount);
        var mobileProducts = await _productService.GetHomeCategoryProductsAsync(MobileCategoryName, SectionProductCount, orderByNewest: true);
        var discountedProducts = await _productService.GetHomeDiscountedProductsAsync(SectionProductCount);
        var perfumeProducts = await _productService.GetHomeCategoryProductsAsync(PerfumeCategoryName, SectionProductCount);

        var model = new HomeIndexDto(
            HeroBanners: SelectBannersForDevice(topBanners, normalizedDevice),
            PromoBanners: SelectBannersForDevice(bottomBanners, normalizedDevice),
            ProductCarousels: new List<HomeProductCarouselDto>
            {
                new(
                    Id: 1,
                    Title: "کالای دیجیتال",
                    ViewAllLink: CategoryLink(DigitalCategoryName),
                    Variant: "default",
                    Products: digitalProducts
                        .Take(SectionProductCount)
                        .Select(product => ToHomeProduct(product))
                        .ToList()),
                new(
                    Id: 2,
                    Title: "موبایل",
                    ViewAllLink: CategoryLink(MobileCategoryName),
                    Variant: "default",
                    Products: mobileProducts
                        .OrderByDescending(product => product.Id)
                        .Take(SectionProductCount)
                        .Select(product => ToHomeProduct(product, isNew: true))
                        .ToList()),
                new(
                    Id: 3,
                    Title: "محصولات تخفیف‌دار",
                    ViewAllLink: "/offers",
                    Variant: "special",
                    Products: discountedProducts
                        .Select(product => new { Product = product, Discount = GetBestDiscount(product) })
                        .Where(item => item.Discount is not null)
                        .OrderByDescending(item => item.Discount!.Percentage)
                        .Take(SectionProductCount)
                        .Select(item => ToHomeProduct(item.Product, item.Discount))
                        .ToList()),
                CategoryCarousel(4, "عطر و ادکلن", PerfumeCategoryName, perfumeProducts),
            });

        _homeCacheService.Set(normalizedDevice, model);

        return Ok(model);
    }

    private HomeProductCarouselDto CategoryCarousel(
        int id,
        string title,
        string categoryName,
        IEnumerable<HomeProductSummaryDto> allProducts)
    {
        return new HomeProductCarouselDto(
            Id: id,
            Title: title,
            ViewAllLink: CategoryLink(categoryName),
            Variant: "default",
            Products: allProducts
                .Take(SectionProductCount)
                .Select(product => ToHomeProduct(product))
                .ToList());
    }

    private IReadOnlyList<HomeBannerDto> SelectBannersForDevice(
        IEnumerable<BannerDto> banners,
        string normalizedDevice)
    {
        var isMobile = string.Equals(normalizedDevice, "mobile", StringComparison.OrdinalIgnoreCase);
        var result = new List<HomeBannerDto>();

        foreach (var banner in banners)
        {
            var rawArtwork = isMobile ? banner.MobileImageUrl : banner.ImageUrl;
            var artworkUrl = SanitizeMediaPath(rawArtwork);
            if (string.IsNullOrWhiteSpace(artworkUrl))
                continue;

            var mimeType = ResolveMimeType(artworkUrl);

            result.Add(new HomeBannerDto(
                Id: banner.Id,
                Title: banner.Name,
                Description: banner.Description,
                Link: banner.Link ?? "/",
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

    private HomeProductDto ToHomeProduct(
        HomeProductSummaryDto product,
        ProductDiscountDto? discount = null,
        bool isNew = false)
    {
        discount ??= GetBestDiscount(product);
        var normalizedPrimary = SanitizeMediaPath(product.PrimaryImageUrl);
        var imageUrl = string.IsNullOrWhiteSpace(normalizedPrimary)
            ? null
            : _imageHelper.GetThumbnailUrl(normalizedPrimary) ?? normalizedPrimary;

        return new HomeProductDto(
            Id: product.Id,
            Name: product.Name,
            Price: discount?.OriginalPrice ?? ResolveDisplayPrice(product),
            DiscountPrice: discount?.DiscountPrice,
            DiscountPercentage: discount?.Percentage,
            ImageBase64: null,
            ImageUrl: imageUrl,
            MimeType: ResolveMimeType(imageUrl),
            Rating: 0,
            Category: product.CategoryName,
            IsFavorite: false,
            IsNew: isNew);
    }

    private string? SanitizeMediaPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (value.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;

        var normalized = _imageHelper.NormalizeMediaPath(value);
        return !string.IsNullOrWhiteSpace(normalized)
            ? normalized
            : value.Trim().Replace('\\', '/').TrimStart('/');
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

    private static decimal ResolveDisplayPrice(HomeProductSummaryDto product)
    {
        if (product.Prices == null || product.Prices.Count == 0)
            return 0;

        var availableBatches = product.Prices
            .Where(batch => batch.Quantity - batch.SoldQuantity > 0)
            .ToList();
        var batches = availableBatches.Count > 0 ? availableBatches : product.Prices.ToList();

        return product.PricingStrategy?.Trim().ToLowerInvariant() switch
        {
            "latest" => batches
                .OrderByDescending(batch => batch.EffectiveDate)
                .ThenByDescending(batch => batch.Id)
                .First()
                .Amount,
            "average" => ResolveWeightedAveragePrice(batches),
            _ => batches
                .OrderBy(batch => batch.EffectiveDate)
                .ThenBy(batch => batch.Id)
                .First()
                .Amount
        };
    }

    private static decimal ResolveWeightedAveragePrice(IReadOnlyList<HomeProductBatchPriceDto> batches)
    {
        var weightedBatches = batches
            .Select(batch => new
            {
                batch.Amount,
                Quantity = Math.Max(batch.Quantity - batch.SoldQuantity, 0)
            })
            .Where(batch => batch.Quantity > 0)
            .ToList();

        if (weightedBatches.Count == 0)
            return batches.OrderByDescending(batch => batch.EffectiveDate).First().Amount;

        var totalQuantity = weightedBatches.Sum(batch => batch.Quantity);
        var totalPrice = weightedBatches.Sum(batch => batch.Amount * batch.Quantity);

        return Math.Round(totalPrice / totalQuantity, 2, MidpointRounding.AwayFromZero);
    }

    private static ProductDiscountDto? GetBestDiscount(HomeProductSummaryDto product)
    {
        return product.Prices?
            .Where(price => price.CostPrice > price.Amount && price.Amount > 0)
            .Select(price => new ProductDiscountDto(
                OriginalPrice: price.CostPrice,
                DiscountPrice: price.Amount,
                Percentage: (int)Math.Round((price.CostPrice - price.Amount) * 100 / price.CostPrice)))
            .OrderByDescending(discount => discount.Percentage)
            .FirstOrDefault();
    }

    private static string CategoryLink(string categoryName)
    {
        return $"/category/{Uri.EscapeDataString(categoryName)}";
    }
}

public record HomeIndexDto(
    IReadOnlyList<HomeBannerDto> HeroBanners,
    IReadOnlyList<HomeBannerDto> PromoBanners,
    IReadOnlyList<HomeProductCarouselDto> ProductCarousels);

public record HomeBannerDto(
    int Id,
    string Title,
    string? Description,
    string Link,
    string? ImageBase64,
    string? ImageUrl,
    string MimeType,
    string? Position,
    string? BackgroundColor,
    string? MobileImageBase64 = null,
    string? MobileImageUrl = null,
    string? DesktopImageUrl = null,
    string? Device = null);

public record HomeProductCarouselDto(
    int Id,
    string Title,
    string ViewAllLink,
    string Variant,
    IReadOnlyList<HomeProductDto> Products);

public record HomeProductDto(
    int Id,
    string Name,
    decimal Price,
    decimal? DiscountPrice,
    int? DiscountPercentage,
    string? ImageBase64,
    string? ImageUrl,
    string MimeType,
    decimal Rating,
    string Category,
    bool IsFavorite,
    bool IsNew);

public record ProductDiscountDto(decimal OriginalPrice, decimal DiscountPrice, int Percentage);
