using System.ComponentModel.DataAnnotations.Schema;
using Domain.ValueObjects;

namespace Domain.Entities;

public class Order : BaseModel<string>
{
    public string CustomerId { get; set; }
    public User Customer { get; set; }

    public OrderStatus Status { get; set; } = OrderStatus.Pending;
    public decimal DiscountAmount { get; set; } = 0m;
    public string? AppliedPromotionCode { get; set; }
    public int? AppliedPromotionId { get; set; }
    public decimal TaxRate { get; set; } = 0m;
    public decimal TaxAmount { get; set; } = 0m;
    public decimal ShippingAmount { get; set; } = 0m;
    public decimal TotalAmount => Items.Sum(item => item.Quantity * item.UnitPrice) - DiscountAmount;
    public decimal NetSubtotal => Math.Max(0m, TotalAmount);
    public decimal TotalItems => Items.Sum(item => item.Quantity);
    public decimal SubtotalAmount => Items.Sum(item => item.Subtotal);
    public decimal FinalAmount => NetSubtotal + TaxAmount + ShippingAmount;
    // Notes is required by the database schema, but storefront checkout does not
    // collect it. Default it so orders created without an optional note persist.
    public string Notes { get; set; } = string.Empty;
    public OrderSource Source { get; set; } = OrderSource.Storefront;
    public OrderChannel Channel { get; set; } = OrderChannel.Online;
    public string? BranchId { get; set; }
    public FinanceBranch? Branch { get; set; }
    public string? RegisterId { get; set; }
    public CashRegister? Register { get; set; }
    public string? CashierShiftId { get; set; }
    public CashierShift? CashierShift { get; set; }
    public string? BasketId { get; set; }
    public ShippingAddress ShippingAddress { get; set; } = new ShippingAddress();
    public double? ShippingLatitude { get; set; }
    public double? ShippingLongitude { get; set; }

    [NotMapped]
    public LocationCoordinates? ShippingCoordinates
    {
        get => LocationCoordinates.TryCreate(ShippingLatitude, ShippingLongitude);
        set
        {
            ShippingLatitude = value?.Latitude;
            ShippingLongitude = value?.Longitude;
        }
    }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
    public DateTime? PaymentDate { get; set; }
    public DateTime? ShippingDate { get; set; }
    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();
    public List<Payment> Payments { get; set; } = new();
}
