using System.Diagnostics;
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
    private static readonly TimeSpan WarmupTimeout = TimeSpan.FromSeconds(15);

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
            var sw = Stopwatch.StartNew();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(WarmupTimeout);

            var (desktop, mobile) = await _homeCacheService.RefreshSnapshotsAsync(timeoutCts.Token);
            sw.Stop();
            _logger.LogInformation(
                "Home cache startup warmup populated L1 cache in {ElapsedMs} ms (desktop={DesktopBytes} bytes, mobile={MobileBytes} bytes).",
                sw.ElapsedMilliseconds,
                desktop.JsonBytes.Length,
                mobile.JsonBytes.Length);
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
}
