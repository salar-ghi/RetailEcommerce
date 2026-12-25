namespace Application.DTOs;

public class CategoryPageDataDto
{
    public CategoryDto? Category { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public CategoryDto? ParentCategory { get; set; }
    public IReadOnlyList<CategoryTreeNodeDto> SubCategories { get; set; } = Array.Empty<CategoryTreeNodeDto>();
    public IReadOnlyList<CategoryAttributeDefinitionDto> AttributeDefinitions { get; set; } = new List<CategoryAttributeDefinitionDto>();
    public IReadOnlyList<ProductCardDto> Products { get; set; } = new List<ProductCardDto>();
    public IReadOnlyList<BannerDto> Banners { get; set; } = new List<BannerDto>();
    public int TotalCount { get; set; }
    public int Page { get; set; } = ProductCardQueryHelper.DefaultPage;
    public int PageSize { get; set; } = ProductCardQueryHelper.DefaultPageSize;
    public int TotalPages => PageSize > 0 ? (int)Math.Ceiling((double)TotalCount / PageSize) : 0;
}
