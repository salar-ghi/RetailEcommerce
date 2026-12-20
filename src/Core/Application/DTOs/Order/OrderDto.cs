namespace Application.DTOs;

public class OrderDto
{
    public string Id { get; set; }
    public string UserId { get; set; }
    public string CustomerId { get; set; }
    public string Customer { get; set; }
    public string CustomerPhone { get; set; }
    public string CustomerAddress { get; set; }
    public double? CustomerLatitude { get; set; }
    public double? CustomerLongitude { get; set; }
    public double? ShippingLatitude { get; set; }
    public double? ShippingLongitude { get; set; }
    public LocationCoordinatesDto? Coordinates { get; set; }
    public DateTime OrderDate { get; set; }
    public string Date { get; set; }
    public string Status { get; set; }
    public decimal DiscountAmount { get; set; }
    public string? AppliedPromotionCode { get; set; }
    public int? AppliedPromotionId { get; set; }
    public decimal TaxRate { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal ShippingAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal TotalPrice { get; set; }
    public decimal Total { get; set; }
    public decimal TotalItems { get; set; }
    public decimal FinalTotal { get; set; }
    public string Source { get; set; }
    public string Channel { get; set; }
    public string? BranchId { get; set; }
    public string? RegisterId { get; set; }
    public string? CashierShiftId { get; set; }
    public string? BasketId { get; set; }
    public string Notes { get; set; }
    public ShippingAddressDto ShippingAddress { get; set; }
    public string PaymentMethod { get; set; }
    public string PaymentStatus { get; set; }
    public DateTime? PaymentDate { get; set; }
    public DateTime? ShippingDate { get; set; }
    public List<OrderItemDto> Items { get; set; } = new List<OrderItemDto>();
    public List<PaymentDto> Payments { get; set; } = new();
}
