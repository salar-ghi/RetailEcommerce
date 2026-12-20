namespace Infrastructure.Repositories;

public class PromotionRepository : Repository<Promotion, int>, IPromotionRepository
{
    public PromotionRepository(AppDbContext context) : base(context) { }

    public async Task<IEnumerable<Promotion>> GetActivePromotionsAsync()
    {
        return await QueryWithDetails(asNoTracking: true)
            .Where(p => p.IsEnabled && DateTime.UtcNow >= p.StartDate && DateTime.UtcNow <= p.EndDate)
            .ToListAsync();
    }

    public async Task<IEnumerable<Promotion>> GetPromotionsWithDetailsAsync()
    {
        return await QueryWithDetails(asNoTracking: true)
            .OrderByDescending(p => p.CreatedTime)
            .ToListAsync();
    }

    public async Task<Promotion> GetPromotionWithDetailsAsync(int promotionId, bool asNoTracking = true)
    {
        return await QueryWithDetails(asNoTracking)
            .FirstOrDefaultAsync(p => p.Id == promotionId);
    }

    public async Task<Promotion> GetPromotionByCodeAsync(string code, bool asNoTracking = true)
    {
        var normalizedCode = NormalizeCode(code);
        return await QueryWithDetails(asNoTracking)
            .FirstOrDefaultAsync(p => p.Code == normalizedCode);
    }

    public async Task<bool> PromotionCodeExistsAsync(string code)
    {
        var normalizedCode = NormalizeCode(code);
        return !string.IsNullOrWhiteSpace(normalizedCode)
            && await _context.Promotions.AsNoTracking().AnyAsync(p => p.Code == normalizedCode);
    }

    public async Task AddOrderPromotionAsync(OrderPromotion orderPromotion, CancellationToken cancellationToken = default) =>
        await _context.OrderPromotion.AddAsync(orderPromotion, cancellationToken);

    public async Task AddRedemptionAsync(PromotionRedemption redemption, CancellationToken cancellationToken = default) =>
        await _context.PromotionRedemptions.AddAsync(redemption, cancellationToken);

    public async Task<int> CountUserRedemptionsAsync(int promotionId, string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId)) return 0;
        var normalizedUserId = userId.Trim();
        return await _context.PromotionRedemptions
            .AsNoTracking()
            .CountAsync(r => r.PromotionId == promotionId && r.UserId == normalizedUserId && !r.IsDeleted, cancellationToken);
    }

    public async Task<bool> TryIncrementDiscountUsageAsync(int discountId, CancellationToken cancellationToken = default)
    {
        if (!_context.Database.IsRelational())
        {
            var discount = await _context.Discount
                .AsTracking()
                .FirstOrDefaultAsync(d => d.Id == discountId && !d.IsDeleted, cancellationToken);
            if (discount is null) return false;
            if (discount.MaxUsage.HasValue && discount.UsedCount >= discount.MaxUsage.Value) return false;
            discount.UsedCount += 1;
            discount.ModifiedTime = DateTime.UtcNow;
            return true;
        }

        var updated = await _context.Discount
            .Where(d => d.Id == discountId && !d.IsDeleted && (!d.MaxUsage.HasValue || d.UsedCount < d.MaxUsage.Value))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(d => d.UsedCount, d => d.UsedCount + 1)
                .SetProperty(d => d.ModifiedTime, DateTime.UtcNow),
                cancellationToken);

        if (updated == 0) return false;

        var tracked = _context.ChangeTracker.Entries<Discount>()
            .FirstOrDefault(e => e.Entity.Id == discountId);
        if (tracked is not null)
        {
            tracked.Entity.UsedCount += 1;
            tracked.Property(d => d.UsedCount).OriginalValue = tracked.Entity.UsedCount;
            tracked.Property(d => d.UsedCount).IsModified = false;
        }

        return true;
    }

    public async Task<int> ReleaseOrderPromotionsAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var redemptions = await _context.PromotionRedemptions
            .AsTracking()
            .Where(r => r.OrderId == orderId && !r.IsDeleted)
            .ToListAsync(cancellationToken);

        var orderPromotions = await _context.OrderPromotion
            .AsTracking()
            .Where(op => op.OrderId == orderId)
            .ToListAsync(cancellationToken);

        if (redemptions.Count == 0 && orderPromotions.Count == 0)
        {
            return 0;
        }

        var discountIds = redemptions.Select(r => r.DiscountId).Distinct().ToList();
        var redeemedPromotionIds = redemptions.Select(r => r.PromotionId).ToHashSet();
        var fallbackPromotionIds = orderPromotions
            .Select(op => op.PromotionId)
            .Where(pid => !redeemedPromotionIds.Contains(pid))
            .Distinct()
            .ToList();

        var discounts = await _context.Discount
            .AsTracking()
            .Where(d => (discountIds.Contains(d.Id) || fallbackPromotionIds.Contains(d.PromotionId)) && !d.IsDeleted)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var discount in discounts)
        {
            if (!_context.Database.IsRelational())
            {
                if (discount.UsedCount > 0)
                {
                    discount.UsedCount -= 1;
                    discount.ModifiedTime = now;
                }
            }
            else
            {
                await _context.Discount
                    .Where(d => d.Id == discount.Id && !d.IsDeleted && d.UsedCount > 0)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(d => d.UsedCount, d => d.UsedCount - 1)
                        .SetProperty(d => d.ModifiedTime, now),
                        cancellationToken);

                var tracked = _context.ChangeTracker.Entries<Discount>()
                    .FirstOrDefault(e => e.Entity.Id == discount.Id);
                if (tracked is not null && tracked.Entity.UsedCount > 0)
                {
                    tracked.Entity.UsedCount -= 1;
                    tracked.Property(d => d.UsedCount).OriginalValue = tracked.Entity.UsedCount;
                    tracked.Property(d => d.UsedCount).IsModified = false;
                }
            }
        }

        if (redemptions.Count > 0)
        {
            _context.PromotionRedemptions.RemoveRange(redemptions);
        }
        if (orderPromotions.Count > 0)
        {
            _context.OrderPromotion.RemoveRange(orderPromotions);
        }

        return Math.Max(redemptions.Count, orderPromotions.Count);
    }

    private IQueryable<Promotion> QueryWithDetails(bool asNoTracking)
    {
        var query = _context.Promotions
            .Include(p => p.Conditions)
            .Include(p => p.Discounts)
            .Include(p => p.Products)
            .Include(p => p.Categories)
            .Include(p => p.Brands)
            .Include(p => p.Users)
            .Include(p => p.Roles)
            .Include(p => p.Branches)
            .AsSplitQuery();

        return asNoTracking ? query.AsNoTracking() : query.AsTracking();
    }

    private static string NormalizeCode(string code) => code?.Trim().ToUpperInvariant();
}
