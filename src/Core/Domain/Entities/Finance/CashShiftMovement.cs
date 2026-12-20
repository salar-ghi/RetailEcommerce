namespace Domain.Entities;

public class CashShiftMovement : BaseModel<string>
{
    public string TenantId { get; set; } = string.Empty;
    public string ShiftId { get; set; } = string.Empty;
    public CashierShift Shift { get; set; } = null!;
    public CashShiftMovementType Type { get; set; }
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? CounterpartyAccountId { get; set; }
    public FinanceAccount? CounterpartyAccount { get; set; }
    public string? JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }
    public string? Reason { get; set; }
    public string? PerformedBy { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
}
