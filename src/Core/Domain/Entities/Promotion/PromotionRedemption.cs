namespace Domain.Entities;

public class PromotionRedemption : BaseModel<string>
{
    public int PromotionId { get; set; }
    public Promotion Promotion { get; set; }
    public int DiscountId { get; set; }
    public Discount Discount { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public Order Order { get; set; }
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; }
    public decimal DiscountAmount { get; set; }
    public DateTime RedeemedAt { get; set; } = DateTime.UtcNow;
}
