namespace Domain.Entities;

public class BrandPromotion
{
    public int PromotionId { get; set; }
    public Promotion Promotion { get; set; }
    public int BrandId { get; set; }
    public Brand Brand { get; set; }
}
