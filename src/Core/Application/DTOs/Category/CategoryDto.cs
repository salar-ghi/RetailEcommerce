using System.Text.Json.Serialization;

namespace Application.DTOs;

public record CategoryDto
{
    public int Id { get; set; }
    
    [JsonPropertyName("name")]
    public string Name { get; set; }
    
    [JsonPropertyName("description")]
    public string Description { get; set; }
    
    [JsonPropertyName("parentId")]
    public int? ParentId { get; set; }
    
    [JsonPropertyName("image")]
    public string Image { get; set; }
    public int ProductCount { get; set; }
    public DateTime CreatedAt { get; set; }
}


public record CategoryDetailsDto
{
    public int Id { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public int? ParentId { get; set; }
    public string Image { get; set; }
    public int ProductCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<BrandDto> Brands { get; set; }
}

public sealed class CategoryTreeNodeDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public int? ParentId { get; set; }
    public string Image { get; set; } = string.Empty;
    public int DirectProductCount { get; set; }
    public int TotalProductCount { get; set; }
    public List<CategoryTreeNodeDto> Children { get; set; } = new();
}