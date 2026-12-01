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
/// DailyWebVitals, DailyCampaignMetrics) and cached for 5-15 minutes.
/// Never runs GROUP BY queries over raw UserActivities on dashboard load.
/// </summary>
public interface IActivityAnalyticsReadService
{
    Task<ActivityAnalyticsDashboardDto> GetDashboardAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 20, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyFunnelMetricDto>> GetFunnelMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyProductMetricDto>> GetProductMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailySearchMetricDto>> GetSearchMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, bool zeroResultsOnly = false, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyBannerMetricDto>> GetBannerMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyWebVitalDto>> GetWebVitalsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyCampaignMetricDto>> GetCampaignMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
}
