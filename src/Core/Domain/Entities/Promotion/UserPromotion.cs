namespace Domain.Entities;

public class UserPromotion
{
    public int PromotionId { get; set; }
    public Promotion Promotion { get; set; }
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; }
}
