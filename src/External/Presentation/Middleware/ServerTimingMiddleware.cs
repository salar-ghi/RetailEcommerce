using System.Diagnostics;
using System.Globalization;
using Application.Common;

namespace Presentation.Middleware;

/// <summary>
/// Measures total request duration plus database command count and cumulative SQL time,
/// emitting a W3C Server-Timing header and warning on chatty (&gt;5 queries) or slow (&gt;500 ms) requests.
/// </summary>
public sealed class ServerTimingMiddleware
{
    public const int QueryCountWarningThreshold = 5;
    public const double DurationWarningThresholdMs = 500d;

    private readonly RequestDelegate _next;
    private readonly ILogger<ServerTimingMiddleware> _logger;

    public ServerTimingMiddleware(
        RequestDelegate next,
        ILogger<ServerTimingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        using var scope = RequestDbTimingContext.BeginScope(out var dbMetrics);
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

public static class ServerTimingMiddlewareExtensions
{
    public static IApplicationBuilder UseServerTiming(this IApplicationBuilder builder)
    {
        return builder.UseMiddleware<ServerTimingMiddleware>();
    }
}
