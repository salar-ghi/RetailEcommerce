namespace Domain.IRepositories;

public interface IPromotionRepository : IRepository<Promotion, int>
{
    Task<IEnumerable<Promotion>> GetActivePromotionsAsync();
    Task<IEnumerable<Promotion>> GetPromotionsWithDetailsAsync();
    Task<Promotion> GetPromotionWithDetailsAsync(int promotionId, bool asNoTracking = true);
    Task<Promotion> GetPromotionByCodeAsync(string code, bool asNoTracking = true);
    Task<bool> PromotionCodeExistsAsync(string code);
    Task AddOrderPromotionAsync(OrderPromotion orderPromotion, CancellationToken cancellationToken = default);
    Task AddRedemptionAsync(PromotionRedemption redemption, CancellationToken cancellationToken = default);
    Task<int> CountUserRedemptionsAsync(int promotionId, string userId, CancellationToken cancellationToken = default);
    Task<bool> TryIncrementDiscountUsageAsync(int discountId, CancellationToken cancellationToken = default);
    Task<int> ReleaseOrderPromotionsAsync(string orderId, CancellationToken cancellationToken = default);
}
