namespace Application.DTOs;

public sealed class OrderQueryParams
{
    public int? Page { get; set; }
    public int? PageSize { get; set; }
    public string? Search { get; set; }
    public string? Status { get; set; }
    public string? Channel { get; set; }
    public string? BranchId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
}

public sealed class OrderListItemDto
{
    public string Id { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string CustomerId { get; set; } = string.Empty;
    public string Customer { get; set; } = string.Empty;
    public string CustomerPhone { get; set; } = string.Empty;
    public DateTime OrderDate { get; set; }
    public string Date { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Channel { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public string? RegisterId { get; set; }
    public string? CashierShiftId { get; set; }
    public string? AppliedPromotionCode { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxRate { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal ShippingAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal TotalPrice { get; set; }
    public decimal Total { get; set; }
    public decimal FinalTotal { get; set; }
    public int ItemCount { get; set; }
    public decimal TotalItems { get; set; }
    public int PaymentCount { get; set; }
    public decimal PaidAmount { get; set; }
    public string PaymentMethod { get; set; } = string.Empty;
    public string PaymentStatus { get; set; } = string.Empty;
    public DateTime? PaymentDate { get; set; }
    public DateTime? ShippingDate { get; set; }
    public string Notes { get; set; } = string.Empty;
}
