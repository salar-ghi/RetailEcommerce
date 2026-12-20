namespace Domain.Entities;

public class FinanceNumberSequence
{
    public string TenantId { get; set; } = string.Empty;
    public string SequenceType { get; set; } = string.Empty;
    public int PeriodKey { get; set; }
    public long LastValue { get; set; }
    public DateTime UpdatedOn { get; set; } = DateTime.UtcNow;

    [Timestamp]
    public byte[] RowVersion { get; set; } = Array.Empty<byte>();
}
