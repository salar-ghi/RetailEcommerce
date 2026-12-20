namespace Domain.Entities;

public class Payment : BaseModel<string>
{
    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; }
    public PaymentMethod Method { get; set; }
    public PaymentProvider Provider { get; set; } = PaymentProvider.None;
    public DateTime PaymentDate { get; set; }
    public string TransactionId { get; set; } = string.Empty;
    public string? Authority { get; set; }
    public string? RefId { get; set; }
    public string? CardPanMasked { get; set; }
    public decimal? GatewayFee { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public DateTime? DueDate { get; set; }
    public string FinanceAccountId { get; set; } = string.Empty;
    public string BranchId { get; set; } = string.Empty;

    public int? SupplierId { get; set; }
    public Supplier Supplier { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
    public string OrderId { get; set; } = string.Empty;
    public Order Order { get; set; }
}
