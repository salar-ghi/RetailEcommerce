using Application.Common;

namespace Application.Interfaces;

public interface IUserActivityService
{
    ActivityBatchAcceptedResponse EnqueueBatch(ActivityBatchRequest request, ActivityRequestContext context);
    ActivityIngestionStatsDto GetIngestionStats();
    Task<UserActivityDto> TrackActivityAsync(TrackUserActivityDto dto, CancellationToken cancellationToken = default);
    Task<int> TrackBatchActivitiesAsync(BatchTrackUserActivityDto dto, CancellationToken cancellationToken = default);
    Task<PagedResultDto<UserActivityDto>> GetActivitiesAsync(UserActivityFilterDto filter, CancellationToken cancellationToken = default);
    Task<UserActivitySummaryDto> GetActivitySummaryAsync(string? platform = null, DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyFunnelMetricDto>> GetDailyFunnelMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyProductMetricDto>> GetDailyProductMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyCampaignMetricDto>> GetDailyCampaignMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailySearchMetricDto>> GetDailySearchMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyBannerMetricDto>> GetDailyBannerMetricsAsync(DateTime? fromDate = null, DateTime? toDate = null, int top = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DailyWebVitalDto>> GetDailyWebVitalsAsync(DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default);
}
