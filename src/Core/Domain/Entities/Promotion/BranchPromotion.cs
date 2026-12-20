namespace Domain.Entities;

public class BranchPromotion
{
    public int PromotionId { get; set; }
    public Promotion Promotion { get; set; }
    public string BranchId { get; set; } = string.Empty;
    public FinanceBranch Branch { get; set; }
}
