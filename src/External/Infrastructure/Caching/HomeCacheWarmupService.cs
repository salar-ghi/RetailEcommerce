using Application.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Caching;

/// <summary>
/// Warms desktop and mobile home cache snapshots in the background right after application startup
/// without blocking server readiness or failing startup if SQL Server is slow/unavailable.
/// </summary>
public sealed class HomeCacheWarmupService : IHostedService, IDisposable
{
    private static readonly TimeSpan WarmupTimeout = TimeSpan.FromSeconds(30);
    private static readonly string[] TargetDevices = ["desktop", "mobile"];

    private readonly IHomeCacheService _homeCacheService;
    private readonly ILogger<HomeCacheWarmupService> _logger;
    private readonly CancellationTokenSource _shutdownCts = new();
    private Task? _warmupTask;

    public HomeCacheWarmupService(
        IHomeCacheService homeCacheService,
        ILogger<HomeCacheWarmupService> logger)
    {
        _homeCacheService = homeCacheService ?? throw new ArgumentNullException(nameof(homeCacheService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _warmupTask = Task.Run(() => WarmupAsync(_shutdownCts.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _shutdownCts.Cancel();
        if (_warmupTask != null)
        {
            try
            {
                await Task.WhenAny(_warmupTask, Task.Delay(TimeSpan.FromSeconds(2), cancellationToken));
            }
            catch (OperationCanceledException)
            {
                // Ignore cancellation during host shutdown
            }
        }
    }

    public void Dispose()
    {
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
    }

    private async Task WarmupAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.WhenAll(TargetDevices.Select(device => WarmDeviceAsync(device, cancellationToken)));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore shutdown cancellation
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Home cache startup warmup failed; continuing without pre-warmed snapshots.");
        }
    }

    private async Task WarmDeviceAsync(string device, CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(WarmupTimeout);

            await _homeCacheService.RefreshAsync(device, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore shutdown cancellation
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Home cache warmup failed for device '{Device}'.", device);
        }
    }
}
