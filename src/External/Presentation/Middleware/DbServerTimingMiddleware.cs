using System.Diagnostics;
using System.Globalization;
using Application.Common;
using Infrastructure.Diagnostics;

namespace Presentation.Middleware;

/// <summary>
/// Measures total HTTP request duration plus SQL command count and cumulative DB duration,
/// emits a W3C Server-Timing response header, records per-endpoint metrics into <see cref="DbTelemetryStore"/>,
/// and warns on chatty (&gt;5 queries) or slow (&gt;500 ms) requests.
/// </summary>
public class DbServerTimingMiddleware
{
    public const int QueryCountWarningThreshold = 5;
    public const double DurationWarningThresholdMs = 500d;

    private readonly RequestDelegate _next;
    private readonly ILogger _logger;
    private readonly DbTelemetryStore? _telemetryStore;

    public DbServerTimingMiddleware(
        RequestDelegate next,
        ILogger<DbServerTimingMiddleware> logger,
        DbTelemetryStore? telemetryStore = null)
        : this(next, (ILogger)logger, telemetryStore)
    {
    }

    protected DbServerTimingMiddleware(
        RequestDelegate next,
        ILogger logger,
        DbTelemetryStore? telemetryStore = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _telemetryStore = telemetryStore;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        using var scope = RequestDbTimingContext.BeginScope(out var dbMetrics);
        context.Items[DbTelemetryInterceptor.HttpContextMetricsKey] = dbMetrics;
        var stopwatch = Stopwatch.StartNew();

        context.Response.OnStarting(() =>
        {
            var dbMs = dbMetrics.TotalDurationMs;
            var totalMs = stopwatch.Elapsed.TotalMilliseconds;
            var queryCount = dbMetrics.CommandCount;

            var headerValue = string.Format(
                CultureInfo.InvariantCulture,
                "db;dur={0:F2};desc=\"{1} queries\", total;dur={2:F2}",
                dbMs,
                queryCount,
                totalMs);

            context.Response.Headers["Server-Timing"] = headerValue;
            return Task.CompletedTask;
        });

        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            var totalMs = stopwatch.Elapsed.TotalMilliseconds;
            var dbMs = dbMetrics.TotalDurationMs;
            var queryCount = dbMetrics.CommandCount;

            var routeOrPath = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText
                              ?? context.Request.Path.Value;
            _telemetryStore?.RecordHttpRequest(
                context.Request.Method,
                routeOrPath,
                queryCount,
                dbMs,
                totalMs);

            if (queryCount > QueryCountWarningThreshold || totalMs > DurationWarningThresholdMs)
            {
                _logger.LogWarning(
                    "Slow/chatty request detected: {Method} {Path} responded {StatusCode} in {TotalMs:F2} ms ({QueryCount} SQL queries, {DbMs:F2} ms DB).",
                    context.Request.Method,
                    context.Request.Path.Value,
                    context.Response.StatusCode,
                    totalMs,
                    queryCount,
                    dbMs);
            }
        }
    }
}

public static class DbServerTimingMiddlewareExtensions
{
    public static IApplicationBuilder UseDbServerTiming(this IApplicationBuilder builder)
    {
        return builder.UseMiddleware<DbServerTimingMiddleware>();
    }
}
