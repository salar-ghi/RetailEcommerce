using Application.DTOs;
using Application.Interfaces;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure.Services;

/// <summary>
/// Dedicated CQRS read-side analytics service for store-panel dashboards.
/// Reads ONLY from compact pre-aggregated summary tables via a pooled ActivityDbContext
/// (never scans raw UserActivities or runs heavy GROUP BY over raw events) and caches
/// responses in IMemoryCache/Redis for 5-15 minutes.
/// </summary>
public sealed class ActivityAnalyticsReadService : IActivityAnalyticsReadService
{
    private readonly IDbContextFactory<ActivityDbContext> _dbContextFactory;
    private readonly IActivityAnalyticsCache _cache;
    private readonly IServiceScopeFactory? _scopeFactory;

    public ActivityAnalyticsReadService(
        IDbContextFactory<ActivityDbContext> dbContextFactory,
        IActivityAnalyticsCache cache,
        IServiceScopeFactory? scopeFactory = null)
    {
        _dbContextFactory = dbContextFactory;
        _cache = cache;
        _scopeFactory = scopeFactory;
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
            bool isSqlServer;
            await using (var probeDb = await _dbContextFactory.CreateDbContextAsync(ct))
            {
                isSqlServer = probeDb.Database.IsSqlServer();
            }

            // Cap parallel pooled DbContexts to 4 on SQL Server (sequential on single-connection SQLite test DBs).
            using var gate = new SemaphoreSlim(isSqlServer ? 4 : 1);

            async Task<T> RunWithPooledContextAsync<T>(Func<ActivityDbContext, CancellationToken, Task<T>> query)
            {
                await gate.WaitAsync(ct);
                try
                {
                    await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                    return await query(ctx, ct);
                }
                finally
                {
                    gate.Release();
                }
            }

            var funnelTask = RunWithPooledContextAsync((db, token) => QueryFunnelAsync(db, start, end, token));
            var topProductsTask = RunWithPooledContextAsync((db, token) => QueryProductsAsync(db, start, end, clampedTop, token));
            var introComparisonTask = RunWithPooledContextAsync((db, token) => QueryIntroComparisonAsync(db, start, end, token));
            var topSearchesTask = RunWithPooledContextAsync((db, token) => QuerySearchesAsync(db, start, end, clampedTop, zeroResultsOnly: false, token));
            var zeroResultSearchesTask = RunWithPooledContextAsync((db, token) => QuerySearchesAsync(db, start, end, clampedTop, zeroResultsOnly: true, token));
            var bannersTask = RunWithPooledContextAsync((db, token) => QueryBannersAsync(db, start, end, clampedTop, token));
            var webVitalsTask = RunWithPooledContextAsync((db, token) => QueryWebVitalsAsync(db, start, end, token));
            var campaignsTask = RunWithPooledContextAsync((db, token) => QueryCampaignsAsync(db, start, end, token));
            var checkoutStepsTask = RunWithPooledContextAsync((db, token) => QueryCheckoutStepsAsync(db, start, end, deviceType: null, token));
            var checkoutFrictionTask = RunWithPooledContextAsync((db, token) => QueryCheckoutFrictionAsync(db, start, end, deviceType: null, token));
            var filterGapsTask = RunWithPooledContextAsync((db, token) => QueryFilterGapsAsync(db, start, end, clampedTop, zeroResultsOnly: true, token));

            await Task.WhenAll(
                funnelTask,
                topProductsTask,
                introComparisonTask,
                topSearchesTask,
                zeroResultSearchesTask,
                bannersTask,
                webVitalsTask,
                campaignsTask,
                checkoutStepsTask,
                checkoutFrictionTask,
                filterGapsTask);

            return new ActivityAnalyticsDashboardDto
            {
                FromDateUtc = start,
                ToDateUtc = end,
                GeneratedAtUtc = DateTime.UtcNow,
                Funnel = funnelTask.Result,
                TopProducts = topProductsTask.Result,
                IntroComparison = introComparisonTask.Result,
                TopSearches = topSearchesTask.Result,
                ZeroResultSearches = zeroResultSearchesTask.Result,
                Banners = bannersTask.Result,
                WebVitals = webVitalsTask.Result,
                Campaigns = campaignsTask.Result,
                CheckoutSteps = checkoutStepsTask.Result,
                CheckoutFriction = checkoutFrictionTask.Result,
                FilterGaps = filterGapsTask.Result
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

    public Task<IntroComparisonDto> GetIntroComparisonAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var cacheKey = $"intro-cmp:{start:yyyyMMdd}:{end:yyyyMMdd}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            return await QueryIntroComparisonAsync(db, start, end, ct);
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

    public Task<PagedResultDto<UserBehaviorSummaryDto>> GetUsersSummaryAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int page = 1,
        int pageSize = 20,
        string? segment = null,
        string? search = null,
        string? deviceType = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var normalizedPage = page > 0 ? page : 1;
        var normalizedPageSize = pageSize > 0 ? Math.Clamp(pageSize, 1, 200) : 20;
        var normalizedSegment = string.IsNullOrWhiteSpace(segment) ? "all" : segment.Trim().ToLowerInvariant();
        var normalizedDevice = string.IsNullOrWhiteSpace(deviceType) ? "all" : deviceType.Trim().ToLowerInvariant();
        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? string.Empty : search.Trim().ToLowerInvariant();

        var cacheKey = $"users:{start:yyyyMMdd}:{end:yyyyMMdd}:{normalizedPage}:{normalizedPageSize}:{normalizedSegment}:{normalizedDevice}:{normalizedSearch}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);

            var baseQuery = db.DailyUserMetrics
                .AsNoTracking()
                .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end);

            if (normalizedDevice != "all")
                baseQuery = baseQuery.Where(x => x.PrimaryDevice == normalizedDevice);

            // Aggregate per canonical visitor across [start, end] in SQL first
            var aggregatedQuery = baseQuery
                .GroupBy(x => x.VisitorKey)
                .Select(g => new
                {
                    VisitorKey = g.Key,
                    UserId = g.Max(x => x.UserId),
                    AnonymousId = g.Max(x => x.AnonymousId),
                    IsAnonymousInt = g.Min(x => x.IsAnonymous ? 1 : 0),
                    SessionCount = g.Sum(x => x.SessionCount),
                    TotalEvents = g.Sum(x => x.TotalEvents),
                    ProductImpressions = g.Sum(x => x.ProductImpressions),
                    ProductViews = g.Sum(x => x.ProductViews),
                    AddToCartCount = g.Sum(x => x.AddToCartCount),
                    CheckoutStartCount = g.Sum(x => x.CheckoutStartCount),
                    PurchaseCount = g.Sum(x => x.PurchaseCount),
                    TotalRevenue = g.Sum(x => x.TotalRevenue),
                    ZeroResultSearches = g.Sum(x => x.ZeroResultSearches),
                    CheckoutFrictionCount = g.Sum(x => x.CheckoutFrictionCount),
                    PromoAttempts = g.Sum(x => x.PromoAttempts),
                    PrimaryDevice = g.Max(x => x.PrimaryDevice),
                    LastUtmSource = g.Max(x => x.LastUtmSource),
                    LastUtmCampaign = g.Max(x => x.LastUtmCampaign),
                    LastActiveAt = g.Max(x => x.LastActiveAtUtc),
                    LcpSumMs = g.Sum(x => x.LcpSumMs),
                    LcpSampleCount = g.Sum(x => x.LcpSampleCount)
                });

            aggregatedQuery = normalizedSegment switch
            {
                "high_intent" => aggregatedQuery.Where(x => x.PurchaseCount > 0 || x.CheckoutStartCount > 0),
                "cart_abandoner" => aggregatedQuery.Where(x => x.AddToCartCount > 0 && x.PurchaseCount == 0),
                "friction_hit" => aggregatedQuery.Where(x => x.CheckoutFrictionCount > 0),
                "zero_search" => aggregatedQuery.Where(x => x.ZeroResultSearches > 0),
                _ => aggregatedQuery
            };

            if (!string.IsNullOrEmpty(normalizedSearch))
            {
                var matchingUserIds = await FindMatchingUserIdsAsync(normalizedSearch, ct);
                aggregatedQuery = aggregatedQuery.Where(x =>
                    x.VisitorKey.ToLower().Contains(normalizedSearch) ||
                    (x.UserId != null && x.UserId.ToLower().Contains(normalizedSearch)) ||
                    (x.AnonymousId != null && x.AnonymousId.ToLower().Contains(normalizedSearch)) ||
                    (x.UserId != null && matchingUserIds.Contains(x.UserId)));
            }

            var totalCount = await aggregatedQuery.CountAsync(ct);

            var pagedRows = await aggregatedQuery
                .OrderBy(x => x.IsAnonymousInt) // Authenticated users first
                .ThenByDescending(x => x.LastActiveAt)
                .ThenByDescending(x => x.TotalEvents)
                .Skip((normalizedPage - 1) * normalizedPageSize)
                .Take(normalizedPageSize)
                .ToListAsync(ct);

            var pageUserIds = pagedRows
                .Where(r => r.IsAnonymousInt == 0 && !string.IsNullOrWhiteSpace(r.UserId))
                .Select(r => r.UserId!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var pageAnonIds = pagedRows
                .Where(r => !string.IsNullOrWhiteSpace(r.AnonymousId))
                .Select(r => r.AnonymousId!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var userProfiles = await LoadUserProfilesAsync(pageUserIds, ct);

            var visitorProfilesByAnon = new Dictionary<string, Domain.Entities.VisitorProfile>(StringComparer.Ordinal);
            var visitorProfilesByUser = new Dictionary<string, Domain.Entities.VisitorProfile>(StringComparer.Ordinal);
            if (pageAnonIds.Count > 0 || pageUserIds.Count > 0)
            {
                var vProfiles = await db.VisitorProfiles
                    .AsNoTracking()
                    .Where(p =>
                        (pageAnonIds.Count > 0 && pageAnonIds.Contains(p.AnonymousId)) ||
                        (pageUserIds.Count > 0 && p.LinkedUserId != null && pageUserIds.Contains(p.LinkedUserId)))
                    .OrderByDescending(p => p.LastSeenAtUtc)
                    .ToListAsync(ct);

                foreach (var vp in vProfiles)
                {
                    visitorProfilesByAnon.TryAdd(vp.AnonymousId, vp);
                    if (!string.IsNullOrWhiteSpace(vp.LinkedUserId))
                        visitorProfilesByUser.TryAdd(vp.LinkedUserId, vp);
                }
            }

            var items = pagedRows.Select(r =>
            {
                var isAnon = r.IsAnonymousInt == 1 || string.IsNullOrWhiteSpace(r.UserId);
                var displayId = !isAnon
                    ? r.UserId!
                    : r.AnonymousId ?? (r.VisitorKey.StartsWith("a:") || r.VisitorKey.StartsWith("s:") ? r.VisitorKey[2..] : r.VisitorKey);

                UserProfileRow? profile = null;
                if (!isAnon && !string.IsNullOrWhiteSpace(r.UserId))
                    userProfiles.TryGetValue(r.UserId, out profile);

                Domain.Entities.VisitorProfile? visitorProfile = null;
                if (!string.IsNullOrWhiteSpace(r.AnonymousId))
                    visitorProfilesByAnon.TryGetValue(r.AnonymousId, out visitorProfile);
                if (visitorProfile == null && !isAnon && !string.IsNullOrWhiteSpace(r.UserId))
                    visitorProfilesByUser.TryGetValue(r.UserId, out visitorProfile);

                var convPct = r.SessionCount > 0
                    ? Math.Round(100.0 * r.PurchaseCount / r.SessionCount, 2)
                    : 0d;

                return new UserBehaviorSummaryDto
                {
                    UserId = displayId,
                    AnonymousId = r.AnonymousId ?? visitorProfile?.AnonymousId,
                    IsAnonymous = isAnon,
                    FullName = profile?.FullName ?? (isAnon ? $"کاربر مهمان ({displayId[..Math.Min(10, displayId.Length)]})" : null),
                    Username = profile?.Username,
                    PhoneNumber = profile?.PhoneNumber,
                    SessionCount = r.SessionCount,
                    TotalEvents = r.TotalEvents,
                    ProductImpressions = r.ProductImpressions,
                    ProductViews = r.ProductViews,
                    AddToCartCount = r.AddToCartCount,
                    CheckoutStartCount = r.CheckoutStartCount,
                    PurchaseCount = r.PurchaseCount,
                    TotalRevenue = r.TotalRevenue,
                    ZeroResultSearches = r.ZeroResultSearches,
                    CheckoutFrictionCount = r.CheckoutFrictionCount,
                    PromoAttempts = r.PromoAttempts,
                    ConversionRatePct = convPct,
                    PrimaryDevice = string.IsNullOrWhiteSpace(r.PrimaryDevice) ? "unknown" : r.PrimaryDevice,
                    LastUtmSource = r.LastUtmSource ?? visitorProfile?.LastUtmSource,
                    LastUtmCampaign = r.LastUtmCampaign ?? visitorProfile?.LastUtmCampaign,
                    LastActiveAt = r.LastActiveAt,
                    AvgLcpMs = r.LcpSampleCount > 0 ? Math.Round(r.LcpSumMs / r.LcpSampleCount, 0) : null,
                    LastIpAddress = visitorProfile?.LastIpAddress,
                    LastIpMasked = visitorProfile?.LastIpMasked,
                    UserAgentFamily = visitorProfile?.LastUserAgentFamily,
                    Viewport = visitorProfile?.LastViewport,
                    FirstReferrer = visitorProfile?.FirstReferrer,
                    FirstLandingPath = visitorProfile?.FirstLandingPath,
                    LastPath = visitorProfile?.LastPath,
                    FirstSeenAt = visitorProfile?.FirstSeenAtUtc,
                    IsStitchedFromAnonymous = !isAnon && (!string.IsNullOrWhiteSpace(r.AnonymousId) || visitorProfile != null)
                };
            }).ToList();

            return new PagedResultDto<UserBehaviorSummaryDto>
            {
                Items = items,
                TotalCount = totalCount,
                Page = normalizedPage,
                PageSize = normalizedPageSize
            };
        }, cancellationToken);
    }

    public Task<CheckoutFrictionReportDto> GetCheckoutFrictionAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        string? deviceType = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var normalizedDevice = string.IsNullOrWhiteSpace(deviceType) ? null : deviceType.Trim().ToLowerInvariant();
        if (normalizedDevice == "all") normalizedDevice = null;

        var cacheKey = $"checkout-friction:{start:yyyyMMdd}:{end:yyyyMMdd}:{normalizedDevice ?? "all"}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            var steps = await QueryCheckoutStepsAsync(db, start, end, normalizedDevice, ct);
            var friction = await QueryCheckoutFrictionAsync(db, start, end, normalizedDevice, ct);

            return new CheckoutFrictionReportDto
            {
                FromDateUtc = start,
                ToDateUtc = end,
                Steps = steps,
                Friction = friction
            };
        }, cancellationToken);
    }

    public Task<IReadOnlyList<DailyFilterGapMetricDto>> GetFilterGapsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        bool zeroResultsOnly = true,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var clampedTop = Math.Clamp(top, 1, 200);
        var cacheKey = $"filter-gaps:{start:yyyyMMdd}:{end:yyyyMMdd}:{clampedTop}:{zeroResultsOnly}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
            return await QueryFilterGapsAsync(db, start, end, clampedTop, zeroResultsOnly, ct);
        }, cancellationToken);
    }

    public Task<PricingPromoAnalyticsDto> GetPricingPromoAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var (start, end) = NormalizeDateRange(fromDate, toDate);
        var clampedTop = Math.Clamp(top, 1, 200);
        var cacheKey = $"pricing-promo:{start:yyyyMMdd}:{end:yyyyMMdd}:{clampedTop}";

        return _cache.GetOrCreateAsync(cacheKey, async ct =>
        {
            await using var db = await _dbContextFactory.CreateDbContextAsync(ct);

            var rawStrategies = await db.DailyPricingStrategyMetrics
                .AsNoTracking()
                .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
                .GroupBy(x => x.PricingStrategy)
                .Select(g => new
                {
                    PricingStrategy = g.Key,
                    Views = g.Sum(x => x.Views),
                    AddToCarts = g.Sum(x => x.AddToCartCount),
                    Purchases = g.Sum(x => x.PurchaseCount),
                    Revenue = g.Sum(x => x.PurchaseRevenue)
                })
                .OrderByDescending(x => x.AddToCarts)
                .ThenByDescending(x => x.Views)
                .ToListAsync(ct);

            var strategies = rawStrategies.Select(s =>
            {
                var denom = Math.Max(s.Views, s.AddToCarts);
                return new PricingStrategyMetricDto
                {
                    PricingStrategy = s.PricingStrategy,
                    Views = s.Views,
                    AddToCarts = s.AddToCarts,
                    AddToCartRatePct = denom > 0 ? Math.Round(100.0 * s.AddToCarts / denom, 2) : 0,
                    Purchases = s.Purchases,
                    ConversionPct = denom > 0 ? Math.Round(100.0 * s.Purchases / denom, 2) : 0,
                    Revenue = s.Revenue
                };
            }).ToList();

            var groupedPromosQuery = db.DailyPromoMetrics
                .AsNoTracking()
                .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
                .GroupBy(x => x.Code)
                .Select(g => new
                {
                    Code = g.Key,
                    Attempts = g.Sum(x => x.Attempts),
                    SuccessCount = g.Sum(x => x.SuccessCount),
                    FailCount = g.Sum(x => x.FailCount),
                    TopFailReason = g.Max(x => x.TopFailReason),
                    AttributedRevenue = g.Sum(x => x.AttributedRevenue)
                });

            var promosTotalCount = await groupedPromosQuery.CountAsync(ct);
            var rawPromos = await groupedPromosQuery
                .OrderByDescending(x => x.Attempts)
                .Take(clampedTop)
                .ToListAsync(ct);

            var promos = rawPromos.Select(p => new DailyPromoMetricDto
            {
                Code = p.Code,
                Attempts = p.Attempts,
                SuccessCount = p.SuccessCount,
                FailCount = p.FailCount,
                SuccessRatePct = p.Attempts > 0 ? Math.Round(100.0 * p.SuccessCount / p.Attempts, 2) : 0,
                TopFailReason = p.TopFailReason,
                AttributedRevenue = p.AttributedRevenue
            }).ToList();

            var totalAttempts = rawPromos.Sum(p => p.Attempts);
            var totalSuccess = rawPromos.Sum(p => p.SuccessCount);

            return new PricingPromoAnalyticsDto
            {
                FromDateUtc = start,
                ToDateUtc = end,
                Strategies = strategies,
                Promos = promos,
                PromosTotalCount = promosTotalCount,
                OverallPromoSuccessPct = totalAttempts > 0 ? Math.Round(100.0 * totalSuccess / totalAttempts, 2) : 0
            };
        }, cancellationToken);
    }

    private sealed record UserProfileRow(string FullName, string? Username, string? PhoneNumber);

    private async Task<List<string>> FindMatchingUserIdsAsync(string normalizedSearch, CancellationToken ct)
    {
        if (_scopeFactory == null)
            return new List<string>();

        using var scope = _scopeFactory.CreateScope();
        var appDb = scope.ServiceProvider.GetService<AppDbContext>();
        if (appDb == null)
            return new List<string>();

        return await appDb.Users
            .AsNoTracking()
            .Where(u => !u.IsDeleted &&
                        ((u.FirstName != null && u.FirstName.ToLower().Contains(normalizedSearch)) ||
                         (u.LastName != null && u.LastName.ToLower().Contains(normalizedSearch)) ||
                         (u.Username != null && u.Username.ToLower().Contains(normalizedSearch)) ||
                         (u.PhoneNumber != null && u.PhoneNumber.ToLower().Contains(normalizedSearch)) ||
                         (u.Email != null && u.Email.ToLower().Contains(normalizedSearch))))
            .Select(u => u.Id)
            .Take(200)
            .ToListAsync(ct);
    }

    private async Task<Dictionary<string, UserProfileRow>> LoadUserProfilesAsync(
        IReadOnlyList<string> userIds,
        CancellationToken ct)
    {
        var profiles = new Dictionary<string, UserProfileRow>(StringComparer.Ordinal);
        if (_scopeFactory == null || userIds.Count == 0)
            return profiles;

        using var scope = _scopeFactory.CreateScope();
        var appDb = scope.ServiceProvider.GetService<AppDbContext>();
        if (appDb == null)
            return profiles;

        var rows = await appDb.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName, u.Username, u.PhoneNumber })
            .ToListAsync(ct);

        foreach (var u in rows)
        {
            var full = $"{u.FirstName} {u.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(full))
                full = u.Username ?? u.Id;
            profiles[u.Id] = new UserProfileRow(full, u.Username, u.PhoneNumber);
        }

        return profiles;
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
                Step0Sessions = x.Step0Sessions,
                Step1Sessions = x.Step1Sessions,
                Step2Sessions = x.Step2Sessions,
                Step3Sessions = x.Step3Sessions,
                FrictionEvents = x.FrictionEvents,
                PurchaseSessions = x.PurchaseSessions,
                PurchaseCount = x.PurchaseCount,
                PurchaseRevenue = x.PurchaseRevenue
            })
            .ToListAsync(ct);
    }

    /// <summary>
    /// P2 fix: Groups by ProductId across [start, end] in SQL BEFORE sorting and applying .Take(top),
    /// eliminating duplicate per-day rows across 7d/30d/90d date ranges.
    /// </summary>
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
            .GroupBy(x => x.ProductId)
            .Select(g => new DailyProductMetricDto
            {
                MetricDateUtc = g.Max(x => x.MetricDateUtc),
                ProductId = g.Key,
                ProductName = g.Max(x => x.ProductName),
                CategoryName = g.Max(x => x.CategoryName),
                CoverImage = g.Max(x => x.CoverImage),
                InStock = g.Max(x => x.InStock ? 1 : 0) == 1,
                HasIntroduction = g.Max(x => x.HasIntroduction ? 1 : 0) == 1,
                PricingStrategy = g.Max(x => x.PricingStrategy),
                UnitPrice = g.Max(x => x.UnitPrice),
                OosVariantSelectCount = g.Sum(x => x.OosVariantSelectCount),
                Impressions = g.Sum(x => x.Impressions),
                Clicks = g.Sum(x => x.Clicks),
                QuickViews = g.Sum(x => x.QuickViews),
                Views = g.Sum(x => x.Views),
                AddToCartCount = g.Sum(x => x.AddToCartCount),
                RemoveFromCartCount = g.Sum(x => x.RemoveFromCartCount),
                WishlistToggles = g.Sum(x => x.WishlistToggles),
                PurchaseCount = g.Sum(x => x.PurchaseCount),
                PurchaseQuantity = g.Sum(x => x.PurchaseQuantity),
                PurchaseRevenue = g.Sum(x => x.PurchaseRevenue),
                UniqueSessions = g.Sum(x => x.UniqueSessions)
            })
            .OrderByDescending(x => x.PurchaseRevenue)
            .ThenByDescending(x => x.Views)
            .ThenByDescending(x => x.AddToCartCount)
            .ThenByDescending(x => x.Impressions)
            .Take(top)
            .ToListAsync(ct);
    }

    private static async Task<IntroComparisonDto> QueryIntroComparisonAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        CancellationToken ct)
    {
        var buckets = await db.DailyProductMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .GroupBy(x => x.HasIntroduction ? 1 : 0)
            .Select(g => new
            {
                HasIntro = g.Key == 1,
                Views = g.Sum(x => x.Views),
                Carts = g.Sum(x => x.AddToCartCount),
                Purchases = g.Sum(x => x.PurchaseCount)
            })
            .ToListAsync(ct);

        var with = buckets.FirstOrDefault(b => b.HasIntro);
        var without = buckets.FirstOrDefault(b => !b.HasIntro);

        return new IntroComparisonDto
        {
            WithIntroViews = with?.Views ?? 0,
            WithIntroAddToCartPct = with != null && with.Views > 0 ? Math.Round(100.0 * with.Carts / with.Views, 2) : 0,
            WithIntroPurchasePct = with != null && with.Views > 0 ? Math.Round(100.0 * with.Purchases / with.Views, 2) : 0,
            WithoutIntroViews = without?.Views ?? 0,
            WithoutIntroAddToCartPct = without != null && without.Views > 0 ? Math.Round(100.0 * without.Carts / without.Views, 2) : 0,
            WithoutIntroPurchasePct = without != null && without.Views > 0 ? Math.Round(100.0 * without.Purchases / without.Views, 2) : 0
        };
    }

    /// <summary>
    /// P2 fix: Groups by SearchTerm across [start, end] in SQL before .OrderByDescending(...).Take(top).
    /// </summary>
    private static async Task<IReadOnlyList<DailySearchMetricDto>> QuerySearchesAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        int top,
        bool zeroResultsOnly,
        CancellationToken ct)
    {
        var grouped = db.DailySearchMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .GroupBy(x => x.SearchTerm)
            .Select(g => new DailySearchMetricDto
            {
                MetricDateUtc = g.Max(x => x.MetricDateUtc),
                SearchTerm = g.Key,
                SearchCount = g.Sum(x => x.SearchCount),
                ZeroResultCount = g.Sum(x => x.ZeroResultCount),
                ClickThroughCount = g.Sum(x => x.ClickThroughCount),
                UniqueSessions = g.Sum(x => x.UniqueSessions)
            });

        grouped = zeroResultsOnly
            ? grouped
                .Where(x => x.ZeroResultCount > 0)
                .OrderByDescending(x => x.ZeroResultCount)
                .ThenByDescending(x => x.SearchCount)
            : grouped
                .OrderByDescending(x => x.SearchCount)
                .ThenByDescending(x => x.ZeroResultCount);

        return await grouped.Take(top).ToListAsync(ct);
    }

    /// <summary>
    /// P2 fix: Groups by (BannerId, Placement, DeviceType) across [start, end] in SQL before .OrderByDescending(...).Take(top).
    /// </summary>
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
            .GroupBy(x => new { x.BannerId, x.Placement, x.DeviceType })
            .Select(g => new DailyBannerMetricDto
            {
                MetricDateUtc = g.Max(x => x.MetricDateUtc),
                BannerId = g.Key.BannerId,
                BannerName = g.Max(x => x.BannerName),
                Placement = g.Key.Placement,
                DeviceType = g.Key.DeviceType,
                Impressions = g.Sum(x => x.Impressions),
                Clicks = g.Sum(x => x.Clicks),
                AttributedOrders = g.Sum(x => x.AttributedOrders),
                AttributedRevenue = g.Sum(x => x.AttributedRevenue),
                UniqueSessions = g.Sum(x => x.UniqueSessions)
            })
            .OrderByDescending(x => x.Clicks)
            .ThenByDescending(x => x.Impressions)
            .Take(top)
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

    private static async Task<IReadOnlyList<DailyCheckoutStepMetricDto>> QueryCheckoutStepsAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        string? deviceType,
        CancellationToken ct)
    {
        var query = db.DailyCheckoutStepMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end);

        if (!string.IsNullOrWhiteSpace(deviceType))
            query = query.Where(x => x.DeviceType == deviceType);

        return await query
            .GroupBy(x => x.Step)
            .Select(g => new DailyCheckoutStepMetricDto
            {
                Step = g.Key,
                StepName = g.Max(x => x.StepName) ?? string.Empty,
                DeviceType = deviceType ?? "all",
                DistinctSessions = g.Sum(x => x.DistinctSessions),
                MobileSessions = g.Sum(x => x.DeviceType == "mobile" ? x.DistinctSessions : 0),
                DesktopSessions = g.Sum(x => x.DeviceType == "desktop" ? x.DistinctSessions : 0),
                EventCount = g.Sum(x => x.EventCount),
                TotalValue = g.Sum(x => x.TotalValue)
            })
            .OrderBy(x => x.Step)
            .ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<DailyCheckoutFrictionMetricDto>> QueryCheckoutFrictionAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        string? deviceType,
        CancellationToken ct)
    {
        var query = db.DailyCheckoutFrictionMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end);

        if (!string.IsNullOrWhiteSpace(deviceType))
            query = query.Where(x => x.DeviceType == deviceType);

        return await query
            .GroupBy(x => new { x.Step, x.InvalidField, x.DeviceType })
            .Select(g => new DailyCheckoutFrictionMetricDto
            {
                Step = g.Key.Step,
                StepLabel = g.Max(x => x.StepLabel) ?? string.Empty,
                InvalidField = g.Key.InvalidField,
                DeviceType = g.Key.DeviceType,
                ErrorCount = g.Sum(x => x.ErrorCount),
                AffectedSessions = g.Sum(x => x.AffectedSessions),
                TopReason = g.Max(x => x.TopReason)
            })
            .OrderByDescending(x => x.ErrorCount)
            .Take(50)
            .ToListAsync(ct);
    }

    private static async Task<IReadOnlyList<DailyFilterGapMetricDto>> QueryFilterGapsAsync(
        ActivityDbContext db,
        DateTime start,
        DateTime end,
        int top,
        bool zeroResultsOnly,
        CancellationToken ct)
    {
        var grouped = db.DailyFilterGapMetrics
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .GroupBy(x => new { x.CategorySlug, x.Brands, x.AttrKeys })
            .Select(g => new DailyFilterGapMetricDto
            {
                MetricDateUtc = g.Max(x => x.MetricDateUtc),
                CategorySlug = g.Key.CategorySlug,
                Brands = g.Key.Brands,
                AttrKeys = g.Key.AttrKeys,
                FilterSignature = g.Max(x => x.FilterSignature) ?? string.Empty,
                FilterCount = g.Sum(x => x.FilterCount),
                ZeroResultCount = g.Sum(x => x.ZeroResultCount),
                UniqueSessions = g.Sum(x => x.UniqueSessions),
                LastSeenAt = g.Max(x => x.LastSeenAtUtc)
            });

        grouped = zeroResultsOnly
            ? grouped
                .Where(x => x.ZeroResultCount > 0)
                .OrderByDescending(x => x.ZeroResultCount)
                .ThenByDescending(x => x.FilterCount)
            : grouped
                .OrderByDescending(x => x.FilterCount)
                .ThenByDescending(x => x.ZeroResultCount);

        return await grouped.Take(top).ToListAsync(ct);
    }
}
