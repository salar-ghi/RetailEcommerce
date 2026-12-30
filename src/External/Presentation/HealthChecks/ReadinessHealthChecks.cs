using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Presentation.HealthChecks;

public sealed class SqlReadinessHealthCheck : IHealthCheck
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(2);
    private readonly IServiceScopeFactory _scopeFactory;

    public SqlReadinessHealthCheck(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(CheckTimeout);

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!db.Database.IsRelational())
            {
                sw.Stop();
                return HealthCheckResult.Healthy($"Connected (non-relational test database, {sw.ElapsedMilliseconds}ms).");
            }

            var connection = db.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync(timeoutCts.Token);
            }

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            command.CommandTimeout = 2;
            _ = await command.ExecuteScalarAsync(timeoutCts.Token);

            sw.Stop();
            return HealthCheckResult.Healthy(
                $"Connected ({sw.ElapsedMilliseconds}ms)",
                new Dictionary<string, object> { ["latencyMs"] = sw.ElapsedMilliseconds });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return HealthCheckResult.Unhealthy(
                $"Unreachable ({sw.ElapsedMilliseconds}ms): {HealthCheckResponseWriter.SanitizeException(ex)}");
        }
    }
}

public sealed class RedisReadinessHealthCheck : IHealthCheck
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(2);
    private static readonly byte[] PingPayload = "1"u8.ToArray();
    private static readonly DistributedCacheEntryOptions PingEntryOptions = new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(10)
    };

    private readonly IDistributedCache _distributedCache;
    private readonly IConfiguration _configuration;

    public RedisReadinessHealthCheck(
        IDistributedCache distributedCache,
        IConfiguration configuration)
    {
        _distributedCache = distributedCache ?? throw new ArgumentNullException(nameof(distributedCache));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_configuration.GetConnectionString("RedisConnection")))
        {
            return HealthCheckResult.Healthy("Connected (in-memory fallback; Redis not configured).");
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(CheckTimeout);

            await _distributedCache.SetAsync("__health_ready__", PingPayload, PingEntryOptions, timeoutCts.Token);
            _ = await _distributedCache.GetAsync("__health_ready__", timeoutCts.Token);

            sw.Stop();
            return HealthCheckResult.Healthy(
                $"Connected ({sw.ElapsedMilliseconds}ms)",
                new Dictionary<string, object> { ["latencyMs"] = sw.ElapsedMilliseconds });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return HealthCheckResult.Unhealthy(
                $"Unreachable ({sw.ElapsedMilliseconds}ms): {HealthCheckResponseWriter.SanitizeException(ex)}");
        }
    }
}

public static partial class HealthCheckResponseWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"(?i)(password|pwd|user\s*id|uid|server|data\s*source|host|endpoint|secret|key)\s*=\s*[^;,\s""']+")]
    private static partial Regex CredentialKvRegex();

    public static Task WriteReadyJsonAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";

        var checks = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in report.Entries)
        {
            checks[entry.Key] = new
            {
                status = entry.Value.Status.ToString(),
                durationMs = Math.Round(entry.Value.Duration.TotalMilliseconds, 2),
                description = BuildSafeDescription(entry.Value)
            };
        }

        var payload = new
        {
            status = report.Status.ToString(),
            totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 2),
            checks
        };

        return context.Response.WriteAsync(JsonSerializer.Serialize(payload, JsonOptions));
    }

    internal static string SanitizeException(Exception ex)
    {
        var typeName = ex.GetType().Name;
        var message = SanitizeMessage(ex.Message);
        return string.IsNullOrWhiteSpace(message) ? typeName : $"{typeName}: {message}";
    }

    internal static string SanitizeMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var redacted = CredentialKvRegex().Replace(text, "$1=***");
        redacted = redacted.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return redacted.Length > 200 ? redacted[..200] + "..." : redacted;
    }

    private static string BuildSafeDescription(HealthReportEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Description))
        {
            return SanitizeMessage(entry.Description);
        }

        if (entry.Exception is not null)
        {
            return SanitizeException(entry.Exception);
        }

        return entry.Status.ToString();
    }
}
