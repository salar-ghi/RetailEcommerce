namespace Infrastructure.Repositories;

public class UserActivityRepository : Repository<UserActivity, long>, IUserActivityRepository
{
    public UserActivityRepository(AppDbContext context) : base(context) { }

    public async Task<IEnumerable<UserActivity>> GetActivitiesAsync(UserActivityQuery query, CancellationToken cancellationToken = default)
    {
        var dbQuery = BuildFilterQuery(query);

        return await dbQuery
            .OrderByDescending(x => x.OccurredAtUtc)
            .ThenByDescending(x => x.CreatedTime)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task<int> GetActivitiesCountAsync(UserActivityQuery query, CancellationToken cancellationToken = default)
    {
        return await BuildFilterQuery(query).CountAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, int>> GetActionCountsByPlatformAsync(string? platform, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default)
    {
        var dbQuery = _context.Set<UserActivity>().AsNoTracking().Where(x => !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(platform))
            dbQuery = dbQuery.Where(x => x.Platform == platform);

        if (fromDate.HasValue)
            dbQuery = dbQuery.Where(x => x.OccurredAtUtc >= fromDate.Value || x.CreatedTime >= fromDate.Value);

        if (toDate.HasValue)
            dbQuery = dbQuery.Where(x => x.OccurredAtUtc <= toDate.Value || x.CreatedTime <= toDate.Value);

        return await dbQuery
            .GroupBy(x => x.Action)
            .Select(g => new { Action = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Action, x => x.Count, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetLinkedAnonymousIdsAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return Array.Empty<string>();

        return await _context.Set<UserAnonymousLink>()
            .AsNoTracking()
            .Where(l => l.UserId == userId)
            .Select(l => l.AnonymousId)
            .Distinct()
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<VisitorProfile>> GetVisitorProfilesByAnonymousIdsAsync(
        IReadOnlyCollection<string> anonymousIds,
        CancellationToken cancellationToken = default)
    {
        if (anonymousIds == null || anonymousIds.Count == 0)
            return Array.Empty<VisitorProfile>();

        return await _context.Set<VisitorProfile>()
            .AsNoTracking()
            .Where(p => anonymousIds.Contains(p.AnonymousId))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DailyFunnelMetric>> GetDailyFunnelMetricsAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        CancellationToken cancellationToken = default)
    {
        var start = fromDateUtc.Date;
        var end = toDateUtc.Date;

        return await _context.Set<DailyFunnelMetric>()
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.Sessions)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DailyProductMetric>> GetDailyProductMetricsAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var start = fromDateUtc.Date;
        var end = toDateUtc.Date;

        return await _context.Set<DailyProductMetric>()
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.PurchaseRevenue)
            .ThenByDescending(x => x.Views)
            .Take(Math.Clamp(top, 1, 500))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DailyCampaignMetric>> GetDailyCampaignMetricsAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        CancellationToken cancellationToken = default)
    {
        var start = fromDateUtc.Date;
        var end = toDateUtc.Date;

        return await _context.Set<DailyCampaignMetric>()
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.PurchaseRevenue)
            .ThenByDescending(x => x.Sessions)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DailySearchMetric>> GetDailySearchMetricsAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var start = fromDateUtc.Date;
        var end = toDateUtc.Date;

        return await _context.Set<DailySearchMetric>()
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.SearchCount)
            .Take(Math.Clamp(top, 1, 500))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DailyBannerMetric>> GetDailyBannerMetricsAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var start = fromDateUtc.Date;
        var end = toDateUtc.Date;

        return await _context.Set<DailyBannerMetric>()
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenByDescending(x => x.Clicks)
            .ThenByDescending(x => x.Impressions)
            .Take(Math.Clamp(top, 1, 500))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DailyWebVital>> GetDailyWebVitalsAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        CancellationToken cancellationToken = default)
    {
        var start = fromDateUtc.Date;
        var end = toDateUtc.Date;

        return await _context.Set<DailyWebVital>()
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.MetricDateUtc)
            .ThenBy(x => x.MetricName)
            .ThenBy(x => x.RouteGroup)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DailyFilterGapMetric>> GetDailyFilterGapMetricsAsync(
        DateTime fromDateUtc,
        DateTime toDateUtc,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var start = fromDateUtc.Date;
        var end = toDateUtc.Date;

        return await _context.Set<DailyFilterGapMetric>()
            .AsNoTracking()
            .Where(x => x.MetricDateUtc >= start && x.MetricDateUtc <= end)
            .OrderByDescending(x => x.ZeroResultCount)
            .ThenByDescending(x => x.FilterCount)
            .Take(Math.Clamp(top, 1, 500))
            .ToListAsync(cancellationToken);
    }

    private IQueryable<UserActivity> BuildFilterQuery(UserActivityQuery query)
    {
        var dbQuery = _context.Set<UserActivity>().AsNoTracking().Where(x => !x.IsDeleted);

        if (!string.IsNullOrWhiteSpace(query.Platform))
            dbQuery = dbQuery.Where(x => x.Platform == query.Platform);

        if (!string.IsNullOrWhiteSpace(query.UserId))
        {
            if (query.IncludeStitchedAnonymous)
            {
                var linkedAnonymousIds = _context.Set<UserAnonymousLink>()
                    .Where(l => l.UserId == query.UserId)
                    .Select(l => l.AnonymousId);

                dbQuery = dbQuery.Where(x =>
                    x.UserId == query.UserId ||
                    (x.AnonymousId != null && linkedAnonymousIds.Contains(x.AnonymousId)));
            }
            else
            {
                dbQuery = dbQuery.Where(x => x.UserId == query.UserId);
            }
        }

        if (!string.IsNullOrWhiteSpace(query.AnonymousId))
            dbQuery = dbQuery.Where(x => x.AnonymousId == query.AnonymousId);

        if (!string.IsNullOrWhiteSpace(query.SessionId))
            dbQuery = dbQuery.Where(x => x.SessionId == query.SessionId);

        var eventTypeFilter = !string.IsNullOrWhiteSpace(query.EventType) ? query.EventType : query.Action;
        if (!string.IsNullOrWhiteSpace(eventTypeFilter))
            dbQuery = dbQuery.Where(x => x.EventType == eventTypeFilter || x.Action == eventTypeFilter);

        if (!string.IsNullOrWhiteSpace(query.EntityType))
            dbQuery = dbQuery.Where(x => x.EntityType == query.EntityType);

        if (!string.IsNullOrWhiteSpace(query.EntityId))
            dbQuery = dbQuery.Where(x => x.EntityId == query.EntityId);

        if (!string.IsNullOrWhiteSpace(query.DeviceType))
            dbQuery = dbQuery.Where(x => x.DeviceType == query.DeviceType);

        if (!string.IsNullOrWhiteSpace(query.UtmSource))
            dbQuery = dbQuery.Where(x => x.UtmSource == query.UtmSource);

        if (!string.IsNullOrWhiteSpace(query.UtmCampaign))
            dbQuery = dbQuery.Where(x => x.UtmCampaign == query.UtmCampaign);

        if (query.FromDate.HasValue)
            dbQuery = dbQuery.Where(x => x.OccurredAtUtc >= query.FromDate.Value);

        if (query.ToDate.HasValue)
            dbQuery = dbQuery.Where(x => x.OccurredAtUtc <= query.ToDate.Value);

        return dbQuery;
    }
}
