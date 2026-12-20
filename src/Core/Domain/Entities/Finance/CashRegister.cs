namespace Domain.Entities;

public class CashRegister : BaseModel<string>
{
    public string TenantId { get; set; } = string.Empty;
    public string BranchId { get; set; } = string.Empty;
    public FinanceBranch Branch { get; set; } = null!;
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string FinanceAccountId { get; set; } = string.Empty;
    public FinanceAccount FinanceAccount { get; set; } = null!;
    public bool IsActive { get; set; } = true;
    public ICollection<CashierShift> Shifts { get; set; } = new List<CashierShift>();
}
