using System.Text.Json.Serialization;

namespace Application.DTOs;

public sealed class OrderQueryParams
{
    public int? Page { get; set; }
    public int? PageIndex { get; set; }
    public int? PageSize { get; set; }
    public string? Search { get; set; }
    public string? Status { get; set; }
    public string? Channel { get; set; }
    public string? BranchId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }

    [JsonIgnore]
    public int ResolvedPage => Page is > 0 ? Page.Value : (PageIndex is > 0 ? PageIndex.Value : 1);

    [JsonIgnore]
    public int ResolvedPageSize => PageSize is > 0 ? Math.Clamp(PageSize.Value, 1, 100) : 20;
}

public sealed class OrderChannelCountsDto
{
    public int All { get; set; }
    public int Online { get; set; }

    [JsonPropertyName("physical_pos")]
    public int PhysicalPos { get; set; }

    public int Phone { get; set; }
    public int Marketplace { get; set; }
    public int Panel { get; set; }
}

public sealed class OrderPagedResultDto : PagedResultDto<OrderListItemDto>
{
    public OrderChannelCountsDto ChannelCounts { get; set; } = new();
}

public sealed class OrderAnalyticsQueryParams
{
    public string? Range { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public string? Status { get; set; }
    public string? Channel { get; set; }
    public string? BranchId { get; set; }
}

public sealed class OrderAnalyticsDto
{
    public string Range { get; set; } = "monthly";
    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public int TotalOrders { get; set; }
    public int ReportableOrders { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal TotalDiscounts { get; set; }
    public decimal TotalTax { get; set; }
    public decimal TotalShipping { get; set; }
    public decimal AverageOrderValue { get; set; }
    public int UniqueCustomers { get; set; }
    public int ReturnCount { get; set; }
    public decimal ReturnRate { get; set; }
    public int CancelledCount { get; set; }
    public OrderChannelCountsDto ChannelCounts { get; set; } = new();
    public IReadOnlyList<NamedValueDto> StatusBreakdown { get; set; } = Array.Empty<NamedValueDto>();
    public IReadOnlyList<NamedValueDto> ChannelRevenue { get; set; } = Array.Empty<NamedValueDto>();
    public IReadOnlyList<NamedValueDto> PaymentMethods { get; set; } = Array.Empty<NamedValueDto>();
    public IReadOnlyList<OrderAnalyticsTrendPointDto> Trend { get; set; } = Array.Empty<OrderAnalyticsTrendPointDto>();
    public DateTime UpdatedAt { get; set; }
}

public sealed record OrderAnalyticsTrendPointDto(
    string Label,
    DateTime Date,
    int Orders,
    decimal Revenue,
    int Returns);

public sealed class CustomerSegmentsQueryParams
{
    public string? Segment { get; set; }
    public string? Search { get; set; }
    public int? Page { get; set; }
    public int? PageIndex { get; set; }
    public int? PageSize { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }

    [JsonIgnore]
    public int ResolvedPage => Page is > 0 ? Page.Value : (PageIndex is > 0 ? PageIndex.Value : 1);

    [JsonIgnore]
    public int ResolvedPageSize => PageSize is > 0 ? Math.Clamp(PageSize.Value, 1, 100) : 20;
}

public sealed class CustomerSegmentBucketDto
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int CustomerCount { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal AverageSpend { get; set; }
    public decimal SharePercent { get; set; }
}

public sealed class CustomerSegmentRowDto
{
    public string CustomerId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Segment { get; set; } = string.Empty;
    public int OrderCount { get; set; }
    public decimal TotalSpent { get; set; }
    public decimal AverageOrderValue { get; set; }
    public DateTime? LastOrderDate { get; set; }
    public DateTime? FirstOrderDate { get; set; }
    public int? DaysSinceLastOrder { get; set; }
}

public sealed class CustomerSegmentsResponseDto : PagedResultDto<CustomerSegmentRowDto>
{
    public int TotalCustomers { get; set; }
    public int ActiveCustomers { get; set; }
    public decimal TotalRevenue { get; set; }
    public decimal AverageLifetimeValue { get; set; }
    public IReadOnlyList<CustomerSegmentBucketDto> Segments { get; set; } = Array.Empty<CustomerSegmentBucketDto>();
    public DateTime UpdatedAt { get; set; }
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
