using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Application.Common;
using Domain.Enums;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastructure.Repositories;

public class PromotionRepository : Repository<Promotion, int>, IPromotionRepository
{
    public PromotionRepository(AppDbContext context) : base(context) { }

    public async Task<IEnumerable<Promotion>> GetActivePromotionsAsync()
    {
        if (_context.Database.IsSqlServer())
        {
            return await ExecutePromotionBatchAsync(
                "p.IsEnabled = 1 AND @utcNow >= p.StartDate AND @utcNow <= p.EndDate",
                "p.Id ASC",
                cmd => AddParameter(cmd, "@utcNow", DbType.DateTime, DateTime.UtcNow));
        }

        return await QueryWithDetails(asNoTracking: true)
            .Where(p => p.IsEnabled && DateTime.UtcNow >= p.StartDate && DateTime.UtcNow <= p.EndDate)
            .ToListAsync();
    }

    public async Task<IEnumerable<Promotion>> GetPromotionsWithDetailsAsync()
    {
        if (_context.Database.IsSqlServer())
        {
            return await ExecutePromotionBatchAsync("1 = 1", "p.CreatedTime DESC");
        }

        return await QueryWithDetails(asNoTracking: true)
            .OrderByDescending(p => p.CreatedTime)
            .ToListAsync();
    }

    public async Task<Promotion> GetPromotionWithDetailsAsync(int promotionId, bool asNoTracking = true)
    {
        if (asNoTracking && _context.Database.IsSqlServer())
        {
            var results = await ExecutePromotionBatchAsync(
                "p.Id = @promotionId",
                "p.Id ASC",
                cmd => AddParameter(cmd, "@promotionId", DbType.Int32, promotionId));
            return results.FirstOrDefault()!;
        }

        return await QueryWithDetails(asNoTracking)
            .FirstOrDefaultAsync(p => p.Id == promotionId);
    }

    public async Task<Promotion> GetPromotionByCodeAsync(string code, bool asNoTracking = true)
    {
        var normalizedCode = NormalizeCode(code);
        if (asNoTracking && _context.Database.IsSqlServer())
        {
            if (string.IsNullOrEmpty(normalizedCode))
            {
                return null!;
            }

            var results = await ExecutePromotionBatchAsync(
                "p.PromotionCode = @code",
                "p.Id ASC",
                cmd => AddParameter(cmd, "@code", DbType.String, normalizedCode));
            return results.FirstOrDefault()!;
        }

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

    private async Task<List<Promotion>> ExecutePromotionBatchAsync(
        string whereClause,
        string orderByClause,
        Action<DbCommand>? configureParameters = null)
    {
        if (_context.Database.CurrentTransaction is not null)
        {
            return await ExecutePromotionBatchCoreAsync(whereClause, orderByClause, configureParameters);
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(() => ExecutePromotionBatchCoreAsync(whereClause, orderByClause, configureParameters));
    }

    private async Task<List<Promotion>> ExecutePromotionBatchCoreAsync(
        string whereClause,
        string orderByClause,
        Action<DbCommand>? configureParameters)
    {
        var sql = $"""
            DECLARE @Matched TABLE (Id int PRIMARY KEY);
            INSERT INTO @Matched (Id)
            SELECT p.Id
            FROM dbo.Promotions p
            WHERE {whereClause};

            IF NOT EXISTS (SELECT 1 FROM @Matched)
                RETURN;

            SELECT p.Id, p.PromotionCode, p.Name, p.Description, p.StartDate, p.EndDate,
                   p.IsEnabled, p.Scope, p.Channel, p.MaxDiscountAmount, p.PerUserMaxUsage,
                   p.IsStackable, p.Priority, p.CreatedBy, p.CreatedTime, p.ModifiedBy, p.ModifiedTime, p.IsDeleted
            FROM dbo.Promotions p
            INNER JOIN @Matched m ON m.Id = p.Id
            ORDER BY {orderByClause};

            SELECT c.Id, c.PromotionId, c.Type, c.Value, c.CreatedBy, c.CreatedTime, c.ModifiedBy, c.ModifiedTime, c.IsDeleted
            FROM dbo.PromotionConditions c
            INNER JOIN @Matched m ON m.Id = c.PromotionId;

            SELECT d.Id, d.PromotionId, d.Type, d.Value, d.MaxUsage, d.UsedCount, d.CreatedBy, d.CreatedTime, d.ModifiedBy, d.ModifiedTime, d.IsDeleted
            FROM dbo.Discounts d
            INNER JOIN @Matched m ON m.Id = d.PromotionId;

            SELECT pp.PromotionId, pp.ProductId
            FROM dbo.ProductPromotions pp
            INNER JOIN @Matched m ON m.Id = pp.PromotionId;

            SELECT cp.PromotionId, cp.CategoryId
            FROM dbo.CategoryPromotions cp
            INNER JOIN @Matched m ON m.Id = cp.PromotionId;

            SELECT bp.PromotionId, bp.BrandId
            FROM dbo.BrandPromotions bp
            INNER JOIN @Matched m ON m.Id = bp.PromotionId;

            SELECT up.PromotionId, up.UserId
            FROM dbo.UserPromotions up
            INNER JOIN @Matched m ON m.Id = up.PromotionId;

            SELECT rp.PromotionId, rp.RoleId
            FROM dbo.RolePromotions rp
            INNER JOIN @Matched m ON m.Id = rp.PromotionId;

            SELECT br.PromotionId, br.BranchId
            FROM dbo.BranchPromotions br
            INNER JOIN @Matched m ON m.Id = br.PromotionId;
            """;

        var connection = _context.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await _context.Database.OpenConnectionAsync();
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = CommandType.Text;
            command.Transaction = _context.Database.CurrentTransaction?.GetDbTransaction();

            var timeout = _context.Database.GetCommandTimeout();
            if (timeout.HasValue)
            {
                command.CommandTimeout = timeout.Value;
            }

            configureParameters?.Invoke(command);

            var promotions = new List<Promotion>();
            var map = new Dictionary<int, Promotion>();

            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var promotion = new Promotion
                {
                    Id = reader.GetInt32(0),
                    Code = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    Name = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    Description = reader.IsDBNull(3) ? null! : reader.GetString(3),
                    StartDate = reader.GetDateTime(4),
                    EndDate = reader.GetDateTime(5),
                    IsEnabled = reader.GetBoolean(6),
                    Scope = ParseEnum(reader.IsDBNull(7) ? null : reader.GetString(7), PromotionScope.All),
                    Channel = ParseEnum(reader.IsDBNull(8) ? null : reader.GetString(8), PromotionChannel.All),
                    MaxDiscountAmount = reader.IsDBNull(9) ? null : reader.GetDecimal(9),
                    PerUserMaxUsage = reader.IsDBNull(10) ? null : reader.GetInt32(10),
                    IsStackable = reader.GetBoolean(11),
                    Priority = reader.GetInt32(12),
                    CreatedBy = reader.IsDBNull(13) ? null : reader.GetString(13),
                    CreatedTime = reader.GetDateTime(14),
                    ModifiedBy = reader.IsDBNull(15) ? string.Empty : reader.GetString(15),
                    ModifiedTime = reader.GetDateTime(16),
                    IsDeleted = reader.GetBoolean(17)
                };

                promotions.Add(promotion);
                map[promotion.Id] = promotion;
            }

            if (promotions.Count == 0)
            {
                return promotions;
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var promoId = reader.GetInt32(1);
                    if (map.TryGetValue(promoId, out var promo))
                    {
                        promo.Conditions.Add(new PromotionCondition
                        {
                            Id = reader.GetInt32(0),
                            PromotionId = promoId,
                            Type = ParseEnum(reader.IsDBNull(2) ? null : reader.GetString(2), default(ConditionType)),
                            Value = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                            CreatedBy = reader.IsDBNull(4) ? null : reader.GetString(4),
                            CreatedTime = reader.GetDateTime(5),
                            ModifiedBy = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                            ModifiedTime = reader.GetDateTime(7),
                            IsDeleted = reader.GetBoolean(8)
                        });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var promoId = reader.GetInt32(1);
                    if (map.TryGetValue(promoId, out var promo))
                    {
                        promo.Discounts.Add(new Discount
                        {
                            Id = reader.GetInt32(0),
                            PromotionId = promoId,
                            Type = ParseEnum(reader.IsDBNull(2) ? null : reader.GetString(2), default(DiscountType)),
                            Value = reader.GetDecimal(3),
                            MaxUsage = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                            UsedCount = reader.GetInt32(5),
                            CreatedBy = reader.IsDBNull(6) ? null : reader.GetString(6),
                            CreatedTime = reader.GetDateTime(7),
                            ModifiedBy = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                            ModifiedTime = reader.GetDateTime(9),
                            IsDeleted = reader.GetBoolean(10)
                        });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var promoId = reader.GetInt32(0);
                    if (map.TryGetValue(promoId, out var promo))
                    {
                        promo.Products.Add(new ProductPromotion { PromotionId = promoId, ProductId = reader.GetInt64(1) });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var promoId = reader.GetInt32(0);
                    if (map.TryGetValue(promoId, out var promo))
                    {
                        promo.Categories.Add(new CategoryPromotion { PromotionId = promoId, CategoryId = reader.GetInt32(1) });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var promoId = reader.GetInt32(0);
                    if (map.TryGetValue(promoId, out var promo))
                    {
                        promo.Brands.Add(new BrandPromotion { PromotionId = promoId, BrandId = reader.GetInt32(1) });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var promoId = reader.GetInt32(0);
                    if (map.TryGetValue(promoId, out var promo))
                    {
                        promo.Users.Add(new UserPromotion { PromotionId = promoId, UserId = reader.GetString(1) });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var promoId = reader.GetInt32(0);
                    if (map.TryGetValue(promoId, out var promo))
                    {
                        promo.Roles.Add(new RolePromotion { PromotionId = promoId, RoleId = reader.GetInt32(1) });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var promoId = reader.GetInt32(0);
                    if (map.TryGetValue(promoId, out var promo))
                    {
                        promo.Branches.Add(new BranchPromotion { PromotionId = promoId, BranchId = reader.GetString(1) });
                    }
                }
            }

            return promotions;
        }
        finally
        {
            stopwatch.Stop();
            RequestDbTimingContext.Record(stopwatch.Elapsed);
            if (shouldClose)
            {
                await _context.Database.CloseConnectionAsync();
            }
        }
    }

    private static void AddParameter(DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static TEnum ParseEnum<TEnum>(string? value, TEnum fallback) where TEnum : struct, Enum =>
        !string.IsNullOrWhiteSpace(value) && Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed)
            ? parsed
            : fallback;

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
