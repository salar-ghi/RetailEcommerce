namespace Domain.Entities;

public class Category : BaseModel<int>
{
    public string Name { get; set; }
    public string Description { get; set; }
    public int? ParentId { get; set; }
    public Category? ParentCategory { get; set; }
    public string? ImageUrl { get; set; }
    public bool IsTaxExempt { get; set; }

    public ICollection<CategoryAttribute> Attributes { get; set; } = new List<CategoryAttribute>();
    public ICollection<CategoryAttributeDefinition> CategoryAttributeDefinitions { get; set; } = new List<CategoryAttributeDefinition>();
    public ICollection<Product> Products { get; set; } = new List<Product>();
    public ICollection<BrandCategory> BrandCategories { get; set; } = new List<BrandCategory>();
}