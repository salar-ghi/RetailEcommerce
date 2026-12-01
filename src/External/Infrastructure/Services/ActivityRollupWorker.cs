using Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

/// <summary>
/// Nightly scheduled BackgroundService that rolls up the previous UTC day's raw
/// UserActivities into DailyProductMetrics, DailyCampaignMetrics, and DailySearchTerms
/// and enforces >90-day raw event retention.
/// </summary>
public sealed class ActivityRollupWorker : BackgroundService
{
    private readonly IActivityRollupService _rollupService;
    private readonly ILogger<ActivityRollupWorker> _logger;
    private readonly bool _enabled;
    private readonly int _retentionDays;

    public ActivityRollupWorker(
        IActivityRollupService rollupService,
        ILogger<ActivityRollupWorker> logger,
        IConfiguration? configuration = null)
    {
        _rollupService = rollupService;
        _logger = logger;
        _enabled = configuration?.GetValue<bool?>("ActivityTracking:EnableNightlyRollup") ?? true;
        _retentionDays = configuration?.GetValue<int?>("ActivityTracking:RetentionDays") ?? 90;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled)
        {
            _logger.LogInformation("ActivityRollupWorker is disabled via configuration.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = ComputeDelayUntilNextRunUtc(DateTime.UtcNow);
            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                var yesterdayUtc = DateTime.UtcNow.Date.AddDays(-1);
                await _rollupService.AggregateDateAsync(yesterdayUtc, stoppingToken);

                if (_retentionDays > 0)
                {
                    var purged = await _rollupService.PurgeExpiredRawEventsAsync(_retentionDays, 5000, stoppingToken);
                    if (purged > 0)
                    {
                        _logger.LogInformation("Purged {Count} raw UserActivities older than {Days} days.", purged, _retentionDays);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Nightly ActivityRollupWorker execution failed.");
            }
        }
    }

    /// <summary>
    /// Targets 02:15 UTC daily so yesterday's late-arriving clock-clamped events have settled.
    /// </summary>
    internal static TimeSpan ComputeDelayUntilNextRunUtc(DateTime utcNow)
    {
        var targetToday = utcNow.Date.AddHours(2).AddMinutes(15);
        var nextRun = utcNow < targetToday ? targetToday : targetToday.AddDays(1);
        return nextRun - utcNow;
    }
}
