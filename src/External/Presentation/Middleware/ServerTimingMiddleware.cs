using Infrastructure.Diagnostics;

namespace Presentation.Middleware;

/// <summary>
/// Backward-compatible wrapper around <see cref="DbServerTimingMiddleware"/>.
/// </summary>
public sealed class ServerTimingMiddleware : DbServerTimingMiddleware
{
    public ServerTimingMiddleware(
        RequestDelegate next,
        ILogger<ServerTimingMiddleware> logger,
        DbTelemetryStore? telemetryStore = null)
        : base(next, logger, telemetryStore)
    {
    }
}

public static class ServerTimingMiddlewareExtensions
{
    public static IApplicationBuilder UseServerTiming(this IApplicationBuilder builder)
    {
        return builder.UseMiddleware<DbServerTimingMiddleware>();
    }
}
