namespace Application.DTOs;

public sealed class GlobalSearchResponseDto
{
    public string Query { get; set; } = string.Empty;
    public IReadOnlyList<ProductCardDto> Products { get; set; } = Array.Empty<ProductCardDto>();
    public IReadOnlyList<GlobalSearchCategoryDto> Categories { get; set; } = Array.Empty<GlobalSearchCategoryDto>();
    public IReadOnlyList<GlobalSearchBannerDto> Banners { get; set; } = Array.Empty<GlobalSearchBannerDto>();
    public int TotalProducts { get; set; }
}

public sealed class GlobalSearchCategoryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string? Image { get; set; }
    public string? ThumbnailUrl { get; set; }
    public int? ParentId { get; set; }
}

public sealed class GlobalSearchBannerDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Link { get; set; } = "/";
    public string? ImageUrl { get; set; }
    public string? MobileImageUrl { get; set; }
}
