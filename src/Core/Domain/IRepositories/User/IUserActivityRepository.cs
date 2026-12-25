namespace Domain.IRepositories;

public class UserActivityQuery
{
    public string? Platform { get; set; }
    public string? UserId { get; set; }
    public string? AnonymousId { get; set; }
    public string? SessionId { get; set; }
    public string? Action { get; set; }
    public string? EventType { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? DeviceType { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmCampaign { get; set; }
    public bool IncludeStitchedAnonymous { get; set; } = true;
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

public interface IUserActivityRepository : IRepository<UserActivity, long>
{
    Task<IEnumerable<UserActivity>> GetActivitiesAsync(UserActivityQuery query, CancellationToken cancellationToken = default);
    Task<int> GetActivitiesCountAsync(UserActivityQuery query, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, int>> GetActionCountsByPlatformAsync(string? platform, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetLinkedAnonymousIdsAsync(string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<VisitorProfile>> GetVisitorProfilesByAnonymousIdsAsync(IReadOnlyCollection<string> anonymousIds, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<VisitorProfile>>(Array.Empty<VisitorProfile>());
    Task<IReadOnlyList<DailyFunnelMetric>> GetDailyFunnelMetricsAsync(DateTime fromDateUtc, DateTime toDateUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyProductMetric>> GetDailyProductMetricsAsync(DateTime fromDateUtc, DateTime toDateUtc, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyCampaignMetric>> GetDailyCampaignMetricsAsync(DateTime fromDateUtc, DateTime toDateUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailySearchMetric>> GetDailySearchMetricsAsync(DateTime fromDateUtc, DateTime toDateUtc, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyBannerMetric>> GetDailyBannerMetricsAsync(DateTime fromDateUtc, DateTime toDateUtc, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyWebVital>> GetDailyWebVitalsAsync(DateTime fromDateUtc, DateTime toDateUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyFilterGapMetric>> GetDailyFilterGapMetricsAsync(DateTime fromDateUtc, DateTime toDateUtc, int top = 50, CancellationToken cancellationToken = default);
}
