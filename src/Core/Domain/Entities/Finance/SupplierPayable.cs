namespace Domain.Entities;

public class SupplierPayable : BaseModel<string>
{
    public string TenantId { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public FinanceBranch? Branch { get; set; }
    public int SupplierId { get; set; }
    public Supplier? Supplier { get; set; }
    public long? InventoryBatchId { get; set; }
    public ProductInventoryBatch? InventoryBatch { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }
    public decimal OriginalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public DateTime? DueDate { get; set; }
    public SupplierPayableStatus Status { get; set; } = SupplierPayableStatus.Open;
    public string? Notes { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
