using System.Threading.Channels;
using Application.Common;
using Application.DTOs;

namespace Application.Interfaces;

public interface IActivityIngestionQueue
{
    int Capacity { get; }
    int ApproximateCount { get; }
    long EnqueuedTotal { get; }
    long DroppedTotal { get; }
    long ShedLowPriorityTotal { get; }
    long FlushedTotal { get; }
    ChannelReader<ActivityRecord> Reader { get; }

    bool TryEnqueue(ActivityRecord record);
    void RecordFlushed(int count);
}

public interface IActivityBatchWriter
{
    Task<int> WriteBatchAsync(IReadOnlyList<ActivityRecord> records, CancellationToken cancellationToken = default);
}

public interface IActivityRollupService
{
    Task<ActivityRollupRunResultDto> AggregateDateAsync(DateTime utcDate, CancellationToken cancellationToken = default);
    Task<int> PurgeExpiredRawEventsAsync(int retentionDays = 90, int batchSize = 5000, CancellationToken cancellationToken = default);
    Task<int> NullExpiredIpAddressesAsync(int ipRetentionDays = 30, CancellationToken cancellationToken = default) => Task.FromResult(0);
}

/// <summary>
/// Hybrid L1 (IMemoryCache) + L2 (Redis IDistributedCache) cache for pre-aggregated
/// store-panel analytics read endpoints (5-15 minute TTL, atomic versioned invalidation).
/// </summary>
public interface IActivityAnalyticsCache
{
    TimeSpan CacheDuration { get; }
    Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, CancellationToken cancellationToken = default);
    void Invalidate();
}

/// <summary>
/// CQRS read-side service strictly backed by small pre-aggregated summary tables
/// (DailyFunnelMetrics, DailyProductMetrics, DailySearchMetrics, DailyBannerMetrics,
/// DailyWebVitals, DailyCampaignMetrics, DailyUserMetrics, DailyCheckoutStepMetrics,
/// DailyCheckoutFrictionMetrics, DailyFilterGapMetrics, DailyPricingStrategyMetrics,
/// DailyPromoMetrics) and cached for 5-15 minutes.
/// </summary>
public interface IActivityAnalyticsReadService
{
    Task<ActivityAnalyticsDashboardDto> GetDashboardAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 20, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyFunnelMetricDto>> GetFunnelMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyProductMetricDto>> GetProductMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, CancellationToken cancellationToken = default);
    Task<IntroComparisonDto> GetIntroComparisonAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailySearchMetricDto>> GetSearchMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, bool zeroResultsOnly = false, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyBannerMetricDto>> GetBannerMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyWebVitalDto>> GetWebVitalsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyCampaignMetricDto>> GetCampaignMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<PagedResultDto<UserBehaviorSummaryDto>> GetUsersSummaryAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int page = 1,
        int pageSize = 20,
        string? segment = null,
        string? search = null,
        string? deviceType = null,
        CancellationToken cancellationToken = default);
    Task<CheckoutFrictionReportDto> GetCheckoutFrictionAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        string? deviceType = null,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyFilterGapMetricDto>> GetFilterGapsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        bool zeroResultsOnly = true,
        CancellationToken cancellationToken = default);
    Task<PricingPromoAnalyticsDto> GetPricingPromoAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        CancellationToken cancellationToken = default);
}

public interface IBehaviorGoalService
{
    Task<IReadOnlyList<BehaviorGoalDto>> GetGoalsAsync(string? userId = null, bool includeAll = false, CancellationToken cancellationToken = default);
    Task<BehaviorGoalDto> CreateGoalAsync(CreateBehaviorGoalRequest request, string? createdByUserId = null, CancellationToken cancellationToken = default);
    Task<bool> DeleteGoalAsync(string id, CancellationToken cancellationToken = default);
}
