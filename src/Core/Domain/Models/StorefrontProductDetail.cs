using Domain.Enums;

namespace Domain.Models;

/// <summary>
/// Lean storefront-only projection excluding internal warehouse, supplier, and cost-price data.
/// </summary>
public sealed class StorefrontProductDetail
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public ProductStatus? Status { get; set; }
    public ProductAvailability Availability { get; set; }
    public bool IsActive { get; set; }
    public bool HasExpirationDate { get; set; }
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public int BrandId { get; set; }
    public string BrandName { get; set; } = string.Empty;
    public string? BrandLogo { get; set; }
    public string? PricingStrategy { get; set; }
    public string? WarrantyName { get; set; }
    public int? WarrantyDurationMonths { get; set; }
    public string? SalesUnitMode { get; set; }
    public string? SalesUnitWeightUnit { get; set; }
    public decimal? SalesUnitPricePerWeightUnit { get; set; }
    public decimal? SalesUnitPackWeight { get; set; }
    public string? SalesUnitPackLabel { get; set; }
    public int StockQuantity { get; set; }
    public bool HasStockTrackedBatches { get; set; }
    public decimal Rating { get; set; }
    public int ReviewCount { get; set; }
    public List<string> Images { get; set; } = new();
    public List<StorefrontProductImage> GalleryImages { get; set; } = new();
    public List<StorefrontProductContentBlock> ContentBlocks { get; set; } = new();
    public List<StorefrontProductAttributeValue> AttributeValues { get; set; } = new();
    public List<StorefrontProductVariantDefinition> VariantDefinitions { get; set; } = new();
    public StorefrontProductDimensions? Dimensions { get; set; }
    public List<string> Tags { get; set; } = new();
    public List<StorefrontProductPriceBatch> PriceBatches { get; set; } = new();
}

public sealed class StorefrontProductImage
{
    public string ImageUrl { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsPrimary { get; set; }
}

public sealed class StorefrontProductContentBlock
{
    public long Id { get; set; }
    public string? ClientId { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Text { get; set; }
    public string? ImageUrl { get; set; }
    public string? Caption { get; set; }
    public int SortOrder { get; set; }
}

public sealed class StorefrontProductAttributeValue
{
    public int AttributeDefinitionId { get; set; }
    public string? Code { get; set; }
    public string Name { get; set; } = string.Empty;
    public AttributeDataType DataType { get; set; }
    public string? StringValue { get; set; }
    public int? IntValue { get; set; }
    public decimal? DecimalValue { get; set; }
    public bool? BoolValue { get; set; }
    public DateTime? DateValue { get; set; }
    public int? AttributeOptionId { get; set; }
    public string? AttributeOptionIds { get; set; }
    public string? SelectedOptionLabel { get; set; }
    public string? SelectedOptionValue { get; set; }
    public List<StorefrontAttributeOptionSnapshot> DefinitionOptions { get; set; } = new();
}

public sealed class StorefrontAttributeOptionSnapshot
{
    public int Id { get; set; }
    public string? Label { get; set; }
    public string? Value { get; set; }
    public int SortOrder { get; set; }
}

public sealed class StorefrontProductVariantDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public bool Required { get; set; }
    public int DisplayOrder { get; set; }
    public List<StorefrontProductVariantOption> Options { get; set; } = new();
}

public sealed class StorefrontProductVariantOption
{
    public string DisplayValue { get; set; } = string.Empty;
    public string ActualValue { get; set; } = string.Empty;
    public int DisplayOrder { get; set; }
    public decimal? PriceAdjustment { get; set; }
    public int? StockQuantity { get; set; }
    public string? Sku { get; set; }
    public bool? IsAvailable { get; set; }
}

public sealed class StorefrontProductDimensions
{
    public decimal Length { get; set; }
    public decimal Width { get; set; }
    public decimal Height { get; set; }
    public decimal Weight { get; set; }
    public string? DimensionUnit { get; set; }
    public string? WeightUnit { get; set; }
}

public sealed class StorefrontProductPriceBatch
{
    public long Id { get; set; }
    public decimal SellingPrice { get; set; }
    public DateTime EffectiveDate { get; set; }
    public DateTime CreatedTime { get; set; }
    public int Quantity { get; set; }
    public int SoldQuantity { get; set; }
}
