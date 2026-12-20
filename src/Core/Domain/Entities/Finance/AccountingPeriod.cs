namespace Domain.Entities;

public class AccountingPeriod : BaseModel<string>
{
    public string TenantId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public DateTime StartsOn { get; set; }
    public DateTime EndsOn { get; set; }
    public AccountingPeriodStatus Status { get; set; } = AccountingPeriodStatus.Open;
    public bool IsClosed { get; set; }
    public DateTime? ClosedOn { get; set; }
    public string? ClosedBy { get; set; }
    public DateTime? LockedOn { get; set; }
    public string? LockedBy { get; set; }
}
