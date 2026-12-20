namespace Domain.Entities;

public class CustomerReceivable : BaseModel<string>
{
    public string TenantId { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public FinanceBranch? Branch { get; set; }
    public string CustomerId { get; set; } = string.Empty;
    public User? Customer { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public Order? Order { get; set; }
    public string? PaymentId { get; set; }
    public string? JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }
    public decimal OriginalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public DateTime? DueDate { get; set; }
    public CustomerReceivableStatus Status { get; set; } = CustomerReceivableStatus.Open;
    public string? Notes { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
