namespace Domain.Entities;

public class Promotion : BaseModel<int>
{
    public string Code { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }

    public DateTime StartDate { get; set; }
    public DateTime EndDate { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool IsActive => IsEnabled && DateTime.UtcNow >= StartDate && DateTime.UtcNow <= EndDate;
    public PromotionScope Scope { get; set; } = PromotionScope.All;
    public PromotionChannel Channel { get; set; } = PromotionChannel.All;
    public decimal? MaxDiscountAmount { get; set; }
    public int? PerUserMaxUsage { get; set; }
    public bool IsStackable { get; set; } = false;
    public int Priority { get; set; } = 0;

    public ICollection<PromotionCondition> Conditions { get; set; } = new List<PromotionCondition>();
    public ICollection<Discount> Discounts { get; set; } = new List<Discount>();

    public ICollection<ProductPromotion> Products { get; set; } = new List<ProductPromotion>();
    public ICollection<CategoryPromotion> Categories { get; set; } = new List<CategoryPromotion>();
    public ICollection<BrandPromotion> Brands { get; set; } = new List<BrandPromotion>();
    public ICollection<UserPromotion> Users { get; set; } = new List<UserPromotion>();
    public ICollection<RolePromotion> Roles { get; set; } = new List<RolePromotion>();
    public ICollection<BranchPromotion> Branches { get; set; } = new List<BranchPromotion>();
    public ICollection<OrderPromotion> Orders { get; set; } = new List<OrderPromotion>();
    public ICollection<PromotionRedemption> Redemptions { get; set; } = new List<PromotionRedemption>();
}
