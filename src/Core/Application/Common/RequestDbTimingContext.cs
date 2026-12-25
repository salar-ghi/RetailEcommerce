namespace Application.Common;

/// <summary>
/// Thread-safe, per-request accumulator for database command counts and cumulative execution time.
/// </summary>
public sealed class RequestDbTimingMetrics
{
    private int _commandCount;
    private long _totalDurationTicks;

    public int CommandCount => Volatile.Read(ref _commandCount);

    public TimeSpan TotalDuration => TimeSpan.FromTicks(Interlocked.Read(ref _totalDurationTicks));

    public double TotalDurationMs => TotalDuration.TotalMilliseconds;

    public void Record(TimeSpan duration)
    {
        Interlocked.Increment(ref _commandCount);
        var ticks = duration.Ticks;
        if (ticks > 0)
        {
            Interlocked.Add(ref _totalDurationTicks, ticks);
        }
    }
}

/// <summary>
/// Ambient AsyncLocal scope allowing EF Core command interceptors and raw ADO.NET commands
/// to report round-trip counts and SQL duration to the active HTTP request's Server-Timing middleware.
/// </summary>
public static class RequestDbTimingContext
{
    private static readonly AsyncLocal<RequestDbTimingMetrics?> CurrentMetrics = new();

    public static RequestDbTimingMetrics? Current => CurrentMetrics.Value;

    public static IDisposable BeginScope(out RequestDbTimingMetrics metrics)
    {
        var previous = CurrentMetrics.Value;
        metrics = new RequestDbTimingMetrics();
        CurrentMetrics.Value = metrics;
        return new TimingScope(previous);
    }

    public static void Record(TimeSpan duration)
    {
        CurrentMetrics.Value?.Record(duration);
    }

    private sealed class TimingScope : IDisposable
    {
        private readonly RequestDbTimingMetrics? _previous;
        private int _disposed;

        public TimingScope(RequestDbTimingMetrics? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                CurrentMetrics.Value = _previous;
            }
        }
    }
}
