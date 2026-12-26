namespace Infrastructure.Persistence;

public class DatabaseSeederHostedService : IHostedService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<DatabaseSeederHostedService> _logger;
    private readonly IConfiguration? _configuration;

    public DatabaseSeederHostedService(
        IServiceProvider serviceProvider,
        ILogger<DatabaseSeederHostedService> logger,
        IConfiguration? configuration = null)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _configuration = configuration;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
            await seeder.SeedAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Database seeding was cancelled during application startup.");
            return;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception,
                "Database seeding failed during startup. The application will continue running; seed data can be applied by retrying the hosted service operation later.");
        }

        var runMediaMigrationOnStartup = _configuration?.GetValue<bool>("MediaMigration:RunOnStartup") ?? false;
        if (!runMediaMigrationOnStartup)
        {
            _logger.LogDebug("Startup media storage migration skipped (MediaMigration:RunOnStartup is false).");
            return;
        }

        try
        {
            using var scope = _serviceProvider.CreateScope();
            var mediaMigration = scope.ServiceProvider.GetRequiredService<MediaStorageMigrationService>();
            await mediaMigration.MigrateAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Media storage migration was cancelled during application startup.");
        }
        catch (Exception exception)
        {
            _logger.LogError(exception,
                "Media storage migration failed during startup. The application will continue running and migration can be retried on the next restart.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
