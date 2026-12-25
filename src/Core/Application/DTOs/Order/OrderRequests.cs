using System.ComponentModel.DataAnnotations;

namespace Application.DTOs;

/// <summary>
/// The checkout contract used by the storefront.  It intentionally differs from
/// <see cref="CreateManualOrderRequest"/>, which is the richer admin-panel contract.
/// </summary>
public sealed class CreateStorefrontOrderRequest
{
    [Required]
    public string UserId { get; set; } = string.Empty;

    [Required]
    [MinLength(1)]
    public List<CreateStorefrontOrderItemRequest> Items { get; set; } = new();

    // Kept for compatibility with the checkout client. The server derives the
    // persisted order total from Items and does not trust this client-supplied value.
    public decimal TotalPrice { get; set; }

    public string? ShippingAddress { get; set; }
    public double? ShippingLatitude { get; set; }
    public double? ShippingLongitude { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public LocationCoordinatesDto? Coordinates { get; set; }
    public ShippingAddressDto? ShippingAddressDetails { get; set; }
    public string? Street { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? Province { get; set; }
    public string? PostalCode { get; set; }
    public string? Country { get; set; }
    public string? Notes { get; set; }

    public string PaymentMethod { get; set; } = "online";
    public string? Provider { get; set; }
    public string? BranchId { get; set; }
    public string? PromotionCode { get; set; }
    public string? DiscountCode { get; set; }
    public decimal TaxRate { get; set; }
    public string? ShippingMethod { get; set; }
    public decimal ShippingAmount { get; set; }
}

public sealed class CreateStorefrontOrderItemRequest
{
    [Range(1, long.MaxValue)]
    public long ProductId { get; set; }

    [Range(1, int.MaxValue)]
    public int Quantity { get; set; }

    [Range(0, double.MaxValue)]
    public decimal Price { get; set; }
}

public sealed class UpdateOrderStatusRequest
{
    public OrderStatus Status { get; set; }
}

public sealed class UpdateManualOrderRequest
{
    public string? Status { get; set; }
    public string? CustomerAddress { get; set; }
    public double? CustomerLatitude { get; set; }
    public double? CustomerLongitude { get; set; }
    public double? ShippingLatitude { get; set; }
    public double? ShippingLongitude { get; set; }
    public LocationCoordinatesDto? Coordinates { get; set; }
    public ShippingAddressDto? ShippingAddress { get; set; }
    public string? Notes { get; set; }
}
