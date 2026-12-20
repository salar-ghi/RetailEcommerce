namespace Domain.Entities;

public class CashierShift : BaseModel<string>
{
    public string TenantId { get; set; } = string.Empty;
    public string RegisterId { get; set; } = string.Empty;
    public CashRegister Register { get; set; } = null!;
    public string BranchId { get; set; } = string.Empty;
    public FinanceBranch Branch { get; set; } = null!;
    public string CashierUserId { get; set; } = string.Empty;
    public DateTime OpenedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAt { get; set; }
    public decimal OpeningFloat { get; set; }
    public decimal ExpectedCash { get; set; }
    public decimal? CountedCash { get; set; }
    public decimal? Variance { get; set; }
    public CashierShiftStatus Status { get; set; } = CashierShiftStatus.Open;
    public string? ClosingNotes { get; set; }
    public string? VarianceJournalEntryId { get; set; }
    public JournalEntry? VarianceJournalEntry { get; set; }

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();

    public ICollection<CashShiftMovement> Movements { get; set; } = new List<CashShiftMovement>();
}
