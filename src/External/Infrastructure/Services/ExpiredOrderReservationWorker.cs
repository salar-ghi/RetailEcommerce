using Application.Configuration;
using Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

/// <summary>
/// Periodically scans for PendingPayment orders whose payment session has expired,
/// cancels them, restores reserved inventory/batch SoldQuantity, and releases reserved promotions.
/// </summary>
public sealed class ExpiredOrderReservationWorker : BackgroundService
{
    public const int DefaultIntervalMinutes = 2;
    public static readonly TimeSpan InitialStartupDelay = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ExpiredOrderReservationWorker> _logger;
    private readonly TimeSpan _interval;

    public ExpiredOrderReservationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<ExpiredOrderReservationWorker> logger,
        IOptions<PaymentGatewaysOptions>? gatewayOptions = null)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        var minutes = gatewayOptions?.Value?.ExpirationCheckIntervalMinutes ?? DefaultIntervalMinutes;
        _interval = TimeSpan.FromMinutes(minutes > 0 ? minutes : DefaultIntervalMinutes);
    }

    public TimeSpan Interval => _interval;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(InitialStartupDelay, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        using var timer = new PeriodicTimer(_interval);
        do
        {
            await RunOnceSafeAsync(stoppingToken);
        }
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> RunOnceSafeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var orderService = scope.ServiceProvider.GetRequiredService<IOrderService>();
            var released = await orderService.ReleaseExpiredReservationsAsync(cancellationToken);
            if (released > 0)
            {
                _logger.LogInformation("Released {Count} expired PendingPayment order reservation(s).", released);
            }
            return released;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error while releasing expired order reservations.");
            return 0;
        }
    }
}
