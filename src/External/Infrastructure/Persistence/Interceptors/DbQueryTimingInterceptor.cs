using Infrastructure.Diagnostics;

namespace Infrastructure.Persistence;

/// <summary>
/// Backward-compatible alias for <see cref="DbTelemetryInterceptor"/> preserved for existing tests and registrations.
/// </summary>
public sealed class DbQueryTimingInterceptor : DbTelemetryInterceptor
{
    public DbQueryTimingInterceptor()
    {
    }
}
