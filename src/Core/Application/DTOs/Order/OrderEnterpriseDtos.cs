namespace Application.DTOs;

public enum OrderSourceDto
{
    Storefront = 0,
    AdminManual = 1
}

public enum OrderPaymentMethodDto
{
    Cash = 0,
    Card = 1,
    BankTransfer = 2,
    OnlineGateway = 3,
    Wallet = 4,
    Cheque = 5,
    Credit = 6
}

public sealed class CreateManualOrderRequest
{
    public string? CustomerId { get; set; }
    public string Customer { get; set; } = string.Empty;
    public string? CustomerPhone { get; set; }
    public string? CustomerEmail { get; set; }
    public string? CustomerAddress { get; set; }
    public double? CustomerLatitude { get; set; }
    public double? CustomerLongitude { get; set; }
    public double? ShippingLatitude { get; set; }
    public double? ShippingLongitude { get; set; }
    public LocationCoordinatesDto? Coordinates { get; set; }
    public ShippingAddressDto? ShippingAddress { get; set; }
    public string? Channel { get; set; }
    public string? BranchId { get; set; }
    public string? RegisterId { get; set; }
    public string? CashierShiftId { get; set; }
    public List<CreateOrderItemRequest> Items { get; set; } = new();
    public decimal Total { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxRate { get; set; }
    public string? ShippingMethod { get; set; }
    public decimal ShippingAmount { get; set; }
    public decimal FinalTotal { get; set; }
    public List<OrderPaymentSplitDto> Payments { get; set; } = new();
    public string? PromotionCode { get; set; }
    public string? DiscountCode { get; set; }
    public string? Notes { get; set; }
}

public sealed class CreateOrderItemRequest
{
    public long ProductId { get; set; }
    public string? ProductName { get; set; }
    public int? CategoryId { get; set; }
    public string? CategoryName { get; set; }
    public int? BrandId { get; set; }
    public string? BrandName { get; set; }
    public decimal Quantity { get; set; }
    public string SaleUnit { get; set; } = "piece";
    public string? WeightUnit { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TotalPrice { get; set; }
    public int? SpaceId { get; set; }
    public string? SpaceName { get; set; }
    public int? ZoneId { get; set; }
    public string? ZoneName { get; set; }
    public int? ShelfId { get; set; }
    public string? ShelfCode { get; set; }
    public string? SerialNumber { get; set; }
    public string? BatchCode { get; set; }
}

public sealed class OrderPaymentSplitDto
{
    public string? Id { get; set; }
    public string Method { get; set; } = "cash";
    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Completed;
    public string? GatewayTxnId { get; set; }
    public DateTime? DueDate { get; set; }
    public string? FinanceAccountId { get; set; }
    public string? BranchId { get; set; }
}

public sealed class CreateReturnRequest
{
    public string OrderId { get; set; } = string.Empty;
    public List<ReturnItemDto> Items { get; set; } = new();
    public List<OrderPaymentSplitDto> Refunds { get; set; } = new();
    public decimal TotalRefund { get; set; }
    public string? Notes { get; set; }
}

public sealed class ReturnItemDto
{
    public int OrderItemId { get; set; }
    public long ProductId { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public string Reason { get; set; } = "other";
    public string? Note { get; set; }
}
