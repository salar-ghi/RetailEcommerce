using Application.DTOs;
using Application.Interfaces;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

/// <summary>
/// Dedicated CQRS read-side analytics service for store-panel dashboards.
/// Reads ONLY from compact pre-aggregated summary tables via a pooled ActivityDbContext
/// (never scans raw UserActivities or touches transactional AppDbContext) and caches
/// responses in IMemoryCache/Redis for 5-15 minutes.
/// </summary>
public sealed class ActivityAnalyticsReadService : IActivityAnalyticsReadService
{
    private readonly IDbContextFactory<ActivityDbContext> _dbContextFactory;
    private readonly IActivityAnalyticsCache _cache;

    public ActivityAnalyticsReadService(
        IDbContextFactory<ActivityDbContext> dbContextFactory,
        IActivityAnalyticsCache cache)
    {
        _dbContextFactory = dbContextFactory;
        _cache = cache;
    }

    public Task<ActivityAnalyticsDashboardDto> GetDashboardAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 20,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var clampedTop = Math.Clamp(top, 1, 100);
        var cacheKey = $"dashboard:{start:yyyyMMdd}:{end:yyyyMMdd}:{clampedTop}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);

            var funnel = await QueryFunnelAsync(db, start, end, ct);
            var topProducts = await QueryProductsAsync(db, start, end, clampedTop, ct);
            var topSearches = await QuerySearchesAsync(db, start, end, clampedTop, zeroResultsOnly: false, ct);
            var zeroResultSearches = await QuerySearchesAsync(db, start, end, clampedTop, zeroResultsOnly: true, ct);
            var banners = await QueryBannersAsync(db, start, end, clampedTop, ct);
            var webVitals = await QueryWebVitalsAsync(db, start, end, ct);
            var campaigns = await QueryCampaignsAsync(db, start, end, ct);

            return new ActivityAnalyticsDashboardDto
            {
                FromDateUtc = start,
                ToDateUtc = end,
                GeneratedAtUtc = DateTime.UtcNow,
                Funnel = funnel,
                TopProducts = topProducts,
                TopSearches = topSearches,
                ZeroResultSearches = zeroResultSearches,
                Banners = banners,
                WebVitals = webVitals,
                Campaigns = campaigns
            };
        }, cancellationToken);
    }

    public Task<IReadOnlyList<DailyFunnelMetricDto>> GetFunnelMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var cacheKey = $"funnel:{start:yyyyMMdd}:{end:yyyyMMdd}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            return await QueryFunnelAsync(db, start, end, ct);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<DailyProductMetricDto>> GetProductMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var clampedTop = Math.Clamp(top, 1, 200);
        var cacheKey = $"products:{start:yyyyMMdd}:{end:yyyyMMdd}:{clampedTop}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            return await QueryProductsAsync(db, start, end, clampedTop, ct);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<DailySearchMetricDto>> GetSearchMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        bool zeroResultsOnly = false,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var clampedTop = Math.Clamp(top, 1, 200);
        var cacheKey = $"search:{start:yyyyMMdd}:{end:yyyyMMdd}:{clampedTop}:{zeroResultsOnly}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            return await QuerySearchesAsync(db, start, end, clampedTop, zeroResultsOnly, ct);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<DailyBannerMetricDto>> GetBannerMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var clampedTop = Math.Clamp(top, 1, 200);
        var cacheKey = $"banners:{start:yyyyMMdd}:{end:yyyyMMdd}:{clampedTop}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            return await QueryBannersAsync(db, start, end, clampedTop, ct);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<DailyWebVitalDto>> GetWebVitalsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var cacheKey = $"webvitals:{start:yyyyMMdd}:{end:yyyyMMdd}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            return await QueryWebVitalsAsync(db, start, end, ct);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<DailyCampaignMetricDto>> GetCampaignMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var cacheKey = $"campaigns:{start:yyyyMMdd}:{end:yyyyMMdd}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            return await QueryCampaignsAsync(db, start, end, ct);
        }, cancellationToken);
    }

    private static (DateTime Start, DateTime End) NormalizeDateRange(DateTime? fromDate, DateTime? toDate)
    {
        var end = DateTime.SpecifyKind((toDate ?? DateTime.UtcNow).Date, DateTimeKind.Utc);
        var start = DateTime.SpecifyKind((fromDate ?? end.AddDays(-29)).Date, DateTimeKind.Utc);
        return start <= end ? (start, end) : (end, start);
    }

    private static async Task<IReadOnlyList<DailyFunnelMetricDto>> QueryFunnelAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        CancellationToken ct)
    {
        return await db.DailyFunnelMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.Sessions)
            .Select(x => new DailyFunnelMetricDto
            {
                MetricDateUtc = x.MetricDateUtc,
                DeviceType = x.DeviceType,
                UtmSource = x.UtmSource,
                Sessions = x.Sessions,
                PageViews = x.PageViews,
                ProductViews = x.ProductViews,
                AddToCartSessions = x.AddToCartSessions,
                AddToCartEvents = x.AddToCartEvents,
                CheckoutStepSessions = x.CheckoutStepSessions,
                CheckoutSteps = x.CheckoutSteps,
                PurchaseSessions = x.PurchaseSessions,
                PurchaseCount = x.PurchaseCount,
                PurchaseRevenue = x.PurchaseRevenue
            })
            .ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<DailyProductMetricDto>> QueryProductsAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        int top,
        CancellationToken ct)
    {
        return await db.DailyProductMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.PurchaseRevenue)
            .ThenByDescending(x => x.Views)
            .Take(top)
            .Select(x => new DailyProductMetricDto
            {
                MetricDateUtc = x.MetricDateUtc,
                ProductId = x.ProductId,
                Impressions = x.Impressions,
                Clicks = x.Clicks,
                QuickViews = x.QuickViews,
                Views = x.Views,
                AddToCartCount = x.AddToCartCount,
                RemoveFromCartCount = x.RemoveFromCartCount,
                WishlistToggles = x.WishlistToggles,
                PurchaseCount = x.PurchaseCount,
                PurchaseQuantity = x.PurchaseQuantity,
                PurchaseRevenue = x.PurchaseRevenue,
                UniqueSessions = x.UniqueSessions
            })
            .ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<DailySearchMetricDto>> QuerySearchesAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        int top,
        bool zeroResultsOnly,
        CancellationToken ct)
    {
        var query = db.DailySearchMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end);

        if (zeroResultsOnly)
        {
            query = query.Where(x => x.ZeroResultCount > 0)
                .OrderByDescending(x => x.ZeroResultCount)
                .ThenByDescending(x => x.SearchCount);
        }
        else
        {
            query = query
                .OrderByDescending(x => x.MetricDateUtc)
                .ThenByDescending(x => x.SearchCount);
        }

        return await query
            .Take(top)
            .Select(x => new DailySearchMetricDto
            {
                MetricDateUtc = x.MetricDateUtc,
                SearchTerm = x.SearchTerm,
                SearchCount = x.SearchCount,
                ZeroResultCount = x.ZeroResultCount,
                ClickThroughCount = x.ClickThroughCount,
                UniqueSessions = x.UniqueSessions
            })
            .ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<DailyBannerMetricDto>> QueryBannersAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        int top,
        CancellationToken ct)
    {
        return await db.DailyBannerMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.Clicks)
            .ThenByDescending(x => x.Impressions)
            .Take(top)
            .Select(x => new DailyBannerMetricDto
            {
                MetricDateUtc = x.MetricDateUtc,
                BannerId = x.BannerId,
                Placement = x.Placement,
                DeviceType = x.DeviceType,
                Impressions = x.Impressions,
                Clicks = x.Clicks,
                UniqueSessions = x.UniqueSessions
            })
            .ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<DailyWebVitalDto>> QueryWebVitalsAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        CancellationToken ct)
    {
        return await db.DailyWebVitals
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenBy(x => x.MetricName)
            .ThenBy(x => x.RouteGroup)
            .Select(x => new DailyWebVitalDto
            {
                MetricDateUtc = x.MetricDateUtc,
                MetricName = x.MetricName,
                RouteGroup = x.RouteGroup,
                DeviceType = x.DeviceType,
                SampleCount = x.SampleCount,
                AvgValue = x.AvgValue,
                P50Value = x.P50Value,
                P75Value = x.P75Value,
                P95Value = x.P95Value,
                GoodCount = x.GoodCount,
                NeedsImprovementCount = x.NeedsImprovementCount,
                PoorCount = x.PoorCount
            })
            .ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<DailyCampaignMetricDto>> QueryCampaignsAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        CancellationToken ct)
    {
        return await db.DailyCampaignMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.PurchaseRevenue)
            .ThenByDescending(x => x.Sessions)
            .Select(x => new DailyCampaignMetricDto
            {
                MetricDateUtc = x.MetricDateUtc,
                UtmSource = x.UtmSource,
                UtmMedium = x.UtmMedium,
                UtmCampaign = x.UtmCampaign,
                DeviceType = x.DeviceType,
                Sessions = x.Sessions,
                PageViews = x.PageViews,
                AddToCartCount = x.AddToCartCount,
                CheckoutSteps = x.CheckoutSteps,
                PurchaseCount = x.PurchaseCount,
                PurchaseRevenue = x.PurchaseRevenue
            })
            .ToListAsync(ct);
    }
}
