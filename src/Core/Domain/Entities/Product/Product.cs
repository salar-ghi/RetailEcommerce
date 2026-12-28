using Domain.Enums;

namespace Domain.Entities;

public class Product : BaseModel<long>
{
    public string Name { get; set; }
    public string Description { get; set; }
    public ProductStatus? Status { get; set; }
    public ProductAvailability Availability { get; set; }
    public bool IsActive { get; set; }
    public bool IsTaxExempt { get; set; }
    public bool HasExpirationDate { get; set; } = false;
    public int? SpaceId { get; set; }
    public int? ZoneId { get; set; }
    public int? ShelfId { get; set; }
    public int? ReorderLevel { get; set; }
    public string? QuantityUnit { get; set; }
    public string StorageLocationNote { get; set; }
    public int CategoryId { get; set; }
    [ForeignKey(nameof(CategoryId))]
    public Category Category { get; set; }
    public int BrandId { get; set; }
    [ForeignKey(nameof(BrandId))]
    public Brand Brand { get; set; }
    public ProductDimensions Dimensions { get; set; }
    public ICollection<ProductInventoryBatch> Batches { get; set; } = new List<ProductInventoryBatch>();
    public ICollection<ProductStock> Stocks { get; set; } = new List<ProductStock>();
    public ICollection<ProductVariantDefinition> VariantDefinitions { get; set; } = new List<ProductVariantDefinition>();
    public ICollection<ProductAttribute> Attributes { get; set; } = new List<ProductAttribute>();
    public ICollection<ProductAttributeValue> AttributeValues { get; set; } = new List<ProductAttributeValue>();
    public ICollection<ProductImage> Images { get; set; } = new List<ProductImage>();
    public ICollection<ProductContentBlock> ContentBlocks { get; set; } = new List<ProductContentBlock>();
    public ICollection<ProductReview> Reviews { get; set; } = new List<ProductReview>();
    public ICollection<ProductTag> Tags { get; set; } = new List<ProductTag>();
    public ICollection<ProductSupplier> Suppliers { get; set; } = new List<ProductSupplier>();
    public ICollection<OrderItem> OrderItems { get; set; } = new List<OrderItem>();


    public string? PricingStrategy { get; set; }                 // fifo | latest | average
    public string? WarrantyName { get; set; }
    public int? WarrantyDurationMonths { get; set; }
    public string? SalesUnitMode { get; set; }                   // piece | weight | both
    public string? SalesUnitWeightUnit { get; set; }
    public decimal? SalesUnitPricePerWeightUnit { get; set; }
    public decimal? SalesUnitPackWeight { get; set; }
    public string? SalesUnitPackLabel { get; set; }
}
