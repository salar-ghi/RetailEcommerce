namespace Application.DTOs;

public class StorageSpaceDto
{
    public int Id { get; set; }
    public string Name { get; set; }
    public string Type { get; set; }
    public string Code { get; set; }
    public string Address { get; set; }
    public string Description { get; set; }
    public int Capacity { get; set; }
    public int Used { get; set; }
    public bool IsActive { get; set; } = true;
    public int ZoneCount { get; set; }
    public int ShelfCount { get; set; }
}

public class CreateStorageSpaceDto
{
    public string Name { get; set; }
    public string Type { get; set; }
    public string Code { get; set; }
    public string Address { get; set; }
    public string Description { get; set; }
    public int Capacity { get; set; }
}

public class StorageZoneDto
{
    public int Id { get; set; }
    public int SpaceId { get; set; }
    public string SpaceName { get; set; }
    public string Name { get; set; }
    public string Code { get; set; }
    public string Description { get; set; }
    public bool IsActive { get; set; } = true;
    public int ShelfCount { get; set; }
}

public class CreateStorageZoneDto
{
    public int SpaceId { get; set; }
    public string Name { get; set; }
    public string Code { get; set; }
    public string Description { get; set; }
}

public class ShelfDto
{
    public int Id { get; set; }
    public int SpaceId { get; set; }
    public string SpaceName { get; set; }
    public int? ZoneId { get; set; }
    public string ZoneName { get; set; }
    public string Code { get; set; }
    public string Name { get; set; }
    public int? Level { get; set; }
    public int? Row { get; set; }
    public int? Column { get; set; }
    public int Capacity { get; set; }
    public int Used { get; set; }
    public bool IsActive { get; set; } = true;
}

public class CreateShelfDto
{
    public int SpaceId { get; set; }
    public int? ZoneId { get; set; }
    public string Code { get; set; }
    public string Name { get; set; }
    public int? Level { get; set; }
    public int? Row { get; set; }
    public int? Column { get; set; }
    public int Capacity { get; set; }
}

public class InventoryStockDto
{
    public long Id { get; set; }
    public long ProductId { get; set; }
    public string ProductName { get; set; }
    public long? ProductInventoryBatchId { get; set; }
    public int? ProductVariantOptionId { get; set; }
    public string Sku { get; set; }
    public int Quantity { get; set; }
    public int ReservedQuantity { get; set; }
    public int AvailableQuantity { get; set; }
    public int ReorderThreshold { get; set; }
    public int MinimumStockLevel { get; set; }
    public int? SpaceId { get; set; }
    public string SpaceName { get; set; }
    public int? ZoneId { get; set; }
    public string ZoneName { get; set; }
    public int? ShelfId { get; set; }
    public string ShelfCode { get; set; }
    public string ShelfName { get; set; }
    public string LocationNote { get; set; }
}

public class CreateInventoryStockDto
{
    public long ProductId { get; set; }
    public long? ProductInventoryBatchId { get; set; }
    public int? ProductVariantOptionId { get; set; }
    public string Sku { get; set; }
    public int Quantity { get; set; }
    public int ReorderThreshold { get; set; }
    public int MinimumStockLevel { get; set; }
    public int? SpaceId { get; set; }
    public int? ZoneId { get; set; }
    public int? ShelfId { get; set; }
    public string LocationNote { get; set; }
}

public class InventoryInputDto : CreateInventoryStockDto
{
    public string BatchNumber { get; set; }
    public decimal? CostPrice { get; set; }
    public decimal? SellingPrice { get; set; }
    public decimal? SalePrice { get; set; }
    public string Currency { get; set; }
    // Defaults to the standard customer-facing price when the client does not select a tier.
    public string PricingTier { get; set; } = "retail";
    public int? SupplierId { get; set; }
    public DateTime? ReceivedDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public string Notes { get; set; }
    public InventoryPaymentMode? PaymentMode { get; set; }
    public string? FinanceAccountId { get; set; }
    public string? BranchId { get; set; }
    public DateTime? DueDate { get; set; }
    public string? InvoiceNumber { get; set; }
}

public class StockInputDto
{
    public long Id { get; set; }
    public long ProductId { get; set; }
    public string ProductName { get; set; }
    public string BatchNumber { get; set; }
    public int Quantity { get; set; }
    public int SoldQuantity { get; set; }
    public decimal CostPrice { get; set; }
    public decimal SalePrice { get; set; }
    public string Currency { get; set; }
    public string PricingTier { get; set; }
    public int? SupplierId { get; set; }
    public string SupplierName { get; set; }
    public int? SpaceId { get; set; }
    public string SpaceName { get; set; }
    public int? ZoneId { get; set; }
    public string ZoneName { get; set; }
    public int? ShelfId { get; set; }
    public string ShelfCode { get; set; }
    public DateTime ReceivedDate { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public string Notes { get; set; }
    public DateTime CreatedAt { get; set; }
    public decimal CurrentProductPrice { get; set; }
    public string? PricingStrategy { get; set; }
}

public class InventorySummaryDto
{
    public int TotalSkus { get; set; }
    public int TotalStockUnits { get; set; }
    public int TotalQuantity { get; set; }
    public int TotalReserved { get; set; }
    public int TotalAvailable { get; set; }
    public int LowStockCount { get; set; }
    public int OutOfStockCount { get; set; }
    public int ExpiringSoonCount { get; set; }
    public int SpacesCount { get; set; }
    public int SpaceCount { get; set; }
    public int ZoneCount { get; set; }
    public int ShelfCount { get; set; }
}

public sealed class InventoryInputsQueryParams
{
    public long? ProductId { get; set; }
    public int? SupplierId { get; set; }
    public string? Search { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int? Page { get; set; }
    public int? PageIndex { get; set; }
    public int? PageSize { get; set; }

    public int ResolvedPage => Page is > 0 ? Page.Value : (PageIndex is > 0 ? PageIndex.Value : 1);
    public int ResolvedPageSize => PageSize is > 0 ? Math.Clamp(PageSize.Value, 1, 100) : 20;
}
