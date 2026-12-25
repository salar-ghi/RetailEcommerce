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
    public const int DefaultIpRetentionDays = 30;
    public static readonly TimeSpan DefaultStartupDelay = TimeSpan.FromMinutes(2);

    private readonly IActivityRollupService _rollupService;
    private readonly ILogger<ActivityRollupWorker> _logger;
    private readonly bool _enabled;
    private readonly TimeSpan _rollupInterval;
    private readonly int _retentionDays;
    private readonly int _ipRetentionDays;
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

        var configuredIpRetention = configuration?.GetValue<int?>("ActivityTracking:IpRetentionDays") ?? DefaultIpRetentionDays;
        _ipRetentionDays = configuredIpRetention <= 0 ? 0 : Math.Clamp(configuredIpRetention, 1, 365);
    }

    public TimeSpan RollupInterval => _rollupInterval;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled)
        {
            _logger.LogInformation("ActivityRollupWorker is disabled via configuration.");
            return;
        }

        // Startup jitter delay so rollups never compete with initial storefront traffic.
        try
        {
            await Task.Delay(DefaultStartupDelay, stoppingToken);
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

            // Run raw event retention and raw IP PII nulling once per UTC day.
            if (_lastPurgeDateUtc != todayUtc)
            {
                if (_ipRetentionDays > 0)
                {
                    var nulledIps = await _rollupService.NullExpiredIpAddressesAsync(_ipRetentionDays, stoppingToken);
                    if (nulledIps > 0)
                    {
                        _logger.LogInformation("Nulled raw IpAddress on {Count} UserActivities older than {Days} days.", nulledIps, _ipRetentionDays);
                    }
                }

                if (_retentionDays > 0)
                {
                    var purged = await _rollupService.PurgeExpiredRawEventsAsync(_retentionDays, 5000, stoppingToken);
                    if (purged > 0)
                    {
                        _logger.LogInformation("Purged {Count} raw UserActivities older than {Days} days.", purged, _retentionDays);
                    }
                }

                _lastPurgeDateUtc = todayUtc;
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
