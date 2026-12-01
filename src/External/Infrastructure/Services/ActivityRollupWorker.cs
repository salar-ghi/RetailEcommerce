using Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

/// <summary>
/// Periodic CQRS rollup worker running every 15-60 minutes (default 30 min) so
/// store-panel analytics dashboards read fresh pre-aggregated summary tables
/// without ever running GROUP BY over raw UserActivities. Also runs daily
/// raw-event retention cleanup (60-90 days) once per UTC day.
/// </summary>
public sealed class ActivityRollupWorker : BackgroundService
{
    public const int DefaultRollupIntervalMinutes = 30;
    public const int MinRollupIntervalMinutes = 15;
    public const int MaxRollupIntervalMinutes = 60;
    public const int DefaultRetentionDays = 90;

    private readonly IActivityRollupService _rollupService;
    private readonly ILogger<ActivityRollupWorker> _logger;
    private readonly bool _enabled;
    private readonly TimeSpan _rollupInterval;
    private readonly int _retentionDays;
    private DateTime? _lastPurgeDateUtc;
    private bool _hasRolledYesterdayOnce;

    public ActivityRollupWorker(
        IActivityRollupService rollupService,
        ILogger<ActivityRollupWorker> logger,
        IConfiguration? configuration = null)
    {
        _rollupService = rollupService;
        _logger = logger;
        _enabled = configuration?.GetValue<bool?>("ActivityTracking:EnableRollups")
            ?? configuration?.GetValue<bool?>("ActivityTracking:EnableNightlyRollup")
            ?? true;

        var configuredMinutes = configuration?.GetValue<int?>("ActivityTracking:RollupIntervalMinutes") ?? DefaultRollupIntervalMinutes;
        _rollupInterval = TimeSpan.FromMinutes(Math.Clamp(configuredMinutes, MinRollupIntervalMinutes, MaxRollupIntervalMinutes));

        var configuredRetention = configuration?.GetValue<int?>("ActivityTracking:RetentionDays") ?? DefaultRetentionDays;
        _retentionDays = configuredRetention <= 0 ? 0 : Math.Clamp(configuredRetention, 60, 365);
    }

    public TimeSpan RollupInterval => _rollupInterval;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled)
        {
            _logger.LogInformation("ActivityRollupWorker is disabled via configuration.");
            return;
        }

        // Wait briefly after startup so DB seeding/migrations finish cleanly before first rollup.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        using var timer = new PeriodicTimer(_rollupInterval);

        do
        {
            await RunCycleSafeAsync(stoppingToken);
        }
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunCycleSafeAsync(CancellationToken stoppingToken)
    {
        try
        {
            var nowUtc = DateTime.UtcNow;
            var todayUtc = nowUtc.Date;

            // Always roll up today's UTC summary tables every 15-60 minutes.
            await _rollupService.AggregateDateAsync(todayUtc, stoppingToken);

            // Finalize yesterday's summary tables on first cycle after startup or during the first 90 minutes of a new UTC day.
            if (!_hasRolledYesterdayOnce || nowUtc.TimeOfDay <= TimeSpan.FromMinutes(90))
            {
                await _rollupService.AggregateDateAsync(todayUtc.AddDays(-1), stoppingToken);
                _hasRolledYesterdayOnce = true;
            }

            // Run raw retention cleanup once per UTC day.
            if (_retentionDays > 0 && _lastPurgeDateUtc != todayUtc)
            {
                var purged = await _rollupService.PurgeExpiredRawEventsAsync(_retentionDays, 5000, stoppingToken);
                _lastPurgeDateUtc = todayUtc;
                if (purged > 0)
                {
                    _logger.LogInformation("Purged {Count} raw UserActivities older than {Days} days.", purged, _retentionDays);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Scheduled ActivityRollupWorker cycle failed.");
        }
    }
}
