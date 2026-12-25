using System.Text.Json.Serialization;
using Presentation.Helpers;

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
    public async Task<IActionResult> Index([FromQuery] string? device = null)
    {
        var normalizedDevice = _homeCacheService.NormalizeDevice(device);

        var cached = await _homeCacheService.GetAsync<HomeIndexDto>(normalizedDevice);
        if (cached is not null)
        {
            return HttpCachingHelper.OkWithPublicCacheOrNotModified(this, cached);
        }

        // These service calls share the request-scoped UnitOfWork/DbContext, so they must not
        // run in parallel. EF Core DbContext instances are not thread-safe and will throw
        // if a second query starts before the previous query has completed.
        var topBanners = await _bannerService.GetByPlacementAsync(BannerPageCode.HOME_TOP);
        var bottomBanners = await _bannerService.GetByPlacementAsync(BannerPageCode.HOME_BOTTOM);
        var digitalProducts = SanitizeSummaryCards(await _productService.GetHomeCategoryProductCardsSlimAsync(DigitalCategoryName, SectionProductCount));
        var mobileProducts = SanitizeSummaryCards(await _productService.GetHomeCategoryProductCardsSlimAsync(MobileCategoryName, SectionProductCount, orderByNewest: true));
        var discountedProducts = SanitizeSummaryCards(await _productService.GetHomeDiscountedProductCardsSlimAsync(SectionProductCount));
        var perfumeProducts = SanitizeSummaryCards(await _productService.GetHomeCategoryProductCardsSlimAsync(PerfumeCategoryName, SectionProductCount));

        var carousels = new List<HomeProductCarouselDto>
        {
            new(
                Id: 1,
                Title: "کالای دیجیتال",
                ViewAllLink: CategoryLink(DigitalCategoryName),
                Variant: "default",
                Products: digitalProducts),
            new(
                Id: 2,
                Title: "موبایل",
                ViewAllLink: CategoryLink(MobileCategoryName),
                Variant: "default",
                Products: mobileProducts),
            new(
                Id: 3,
                Title: "محصولات تخفیف‌دار",
                ViewAllLink: "/offers",
                Variant: "special",
                Products: discountedProducts),
            new(
                Id: 4,
                Title: "عطر و ادکلن",
                ViewAllLink: CategoryLink(PerfumeCategoryName),
                Variant: "default",
                Products: perfumeProducts),
        }
        .Where(carousel => carousel.Products.Count > 0)
        .ToList();

        var model = new HomeIndexDto(
            HeroBanners: SelectBannersForDevice(topBanners, normalizedDevice),
            PromoBanners: SelectBannersForDevice(bottomBanners, normalizedDevice),
            ProductCarousels: carousels);

        await _homeCacheService.SetAsync(normalizedDevice, model);

        return HttpCachingHelper.OkWithPublicCacheOrNotModified(this, model);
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

    private string? SanitizeMediaPath(string? value)
    {
        return ProductCardQueryHelper.NormalizeStoredPath(value, _imageHelper);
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

public record HomeIndexDto(
    IReadOnlyList<HomeBannerDto> HeroBanners,
    IReadOnlyList<HomeBannerDto> PromoBanners,
    IReadOnlyList<HomeProductCarouselDto> ProductCarousels);

public record HomeBannerDto(
    int Id,
    string Title,
    string? Description,
    string Link,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ImageBase64,
    string? ImageUrl,
    string MimeType,
    string? Position,
    string? BackgroundColor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MobileImageBase64 = null,
    string? MobileImageUrl = null,
    string? DesktopImageUrl = null,
    string? Device = null);

public record HomeProductCarouselDto(
    int Id,
    string Title,
    string ViewAllLink,
    string Variant,
    IReadOnlyList<ProductCardDto> Products);
