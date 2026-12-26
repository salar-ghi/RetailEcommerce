using System.Text.Json.Serialization;

namespace Application.DTOs;

public sealed record HomeIndexDto(
    IReadOnlyList<HomeBannerDto> HeroBanners,
    IReadOnlyList<HomeBannerDto> PromoBanners,
    IReadOnlyList<HomeProductCarouselDto> ProductCarousels,
    IReadOnlyList<HomeCategoryDto>? Categories = null)
{
    public IReadOnlyList<HomeCategoryDto> Categories { get; init; } = Categories ?? Array.Empty<HomeCategoryDto>();
}

public sealed record HomeCategoryDto(
    int Id,
    string Name,
    string Slug,
    string? Image,
    string? ThumbnailUrl,
    int ProductCount);

public sealed record HomeBannerDto(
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

public sealed record HomeProductCarouselDto(
    int Id,
    string Title,
    string ViewAllLink,
    string Variant,
    IReadOnlyList<ProductCardDto> Products);

public sealed record HomeCacheEnvelope(
    HomeIndexDto Payload,
    string ETag,
    DateTimeOffset RefreshedAtUtc);
