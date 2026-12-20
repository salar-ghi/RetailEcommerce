namespace Domain.Entities;

public class RolePromotion
{
    public int PromotionId { get; set; }
    public Promotion Promotion { get; set; }
    public int RoleId { get; set; }
    public Role Role { get; set; }
}
