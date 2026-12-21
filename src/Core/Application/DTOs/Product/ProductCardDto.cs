using System.Text.Json.Serialization;

namespace Application.DTOs;

public sealed class ProductCardDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? BrandName { get; set; }
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public string? CoverImage { get; set; }
    public decimal Price { get; set; }
    public decimal? DiscountPrice { get; set; }
    public int? DiscountPercentage { get; set; }
    public string PricingStrategy { get; set; } = ProductPricingCalculator.StrategyFifo;
    public decimal Rating { get; set; }
    public int ReviewCount { get; set; }
    public int StockQuantity { get; set; }
    public bool IsInStock { get; set; }
    public string Availability { get; set; } = string.Empty;
    public bool IsNew { get; set; }
    public DateTime CreatedAt { get; set; }
    public bool HasIntroduction { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IntroSummary { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ProductContentBlockDto>? ContentBlocks { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ProductFilterSpecDto>? FilterSpecs { get; set; }
}

public sealed class ProductFilterSpecDto
{
    public int AttributeDefinitionId { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class ProductCatalogQueryParams
{
    public int? Page { get; set; }
    public int? PageSize { get; set; }
    public string? CategorySlug { get; set; }
    public int? CategoryId { get; set; }
    public string? Search { get; set; }
    public string? Sort { get; set; }

    [JsonIgnore]
    public bool HasQueryParameters =>
        Page.HasValue ||
        PageSize.HasValue ||
        !string.IsNullOrWhiteSpace(CategorySlug) ||
        CategoryId.HasValue ||
        !string.IsNullOrWhiteSpace(Search) ||
        !string.IsNullOrWhiteSpace(Sort);
}
