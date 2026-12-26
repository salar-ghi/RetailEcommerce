using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Diagnostics;

public sealed record SlowQueryEntry(
    string NormalizedSql,
    string EndpointPath,
    string HttpMethod,
    double DurationMs,
    double AvgDurationMs,
    long Occurrences,
    long ErrorCount,
    DateTime LastOccurredAtUtc);

public sealed record EndpointQueryStat(
    string Endpoint,
    long RequestCount,
    long TotalQueries,
    double AvgQueryCount,
    int MaxQueryCount,
    double AvgDbMs,
    double MaxDbMs,
    double AvgRequestMs,
    DateTime LastSeenAtUtc);

public sealed record DbTelemetrySnapshot(
    long TotalQueriesTracked,
    int BufferedQueryCount,
    long TotalErrorCount,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double AvgMs,
    double MaxMs,
    double SlowQueryThresholdMs,
    long SlowQueryCount,
    IReadOnlyList<SlowQueryEntry> TopSlowQueries,
    IReadOnlyList<EndpointQueryStat> BusiestEndpointsByQueryCount,
    IReadOnlyList<EndpointQueryStat> SlowestEndpointsByDbTime);

/// <summary>
/// Thread-safe, bounded singleton telemetry store capturing the latest 1,000 SQL commands,
/// top slowest redacted SQL signatures, and per-endpoint SQL query/latency rankings.
/// </summary>
public sealed class DbTelemetryStore
{
    public const int RingBufferCapacity = 1000;
    public const double DefaultSlowQueryThresholdMs = 300d;
    private const int MaxTrackedSqlSignatures = 500;
    private const int MaxTrackedEndpoints = 500;
    private const int TopSlowQueryLimit = 25;
    private const int TopEndpointLimit = 20;

    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex SensitiveLiteralRegex = new(
        @"(?<![A-Za-z0-9_@\]])(?:N?'(?:[^']|'')*'|0x[0-9A-Fa-f]+|-?\d+(?:\.\d+)?)(?![A-Za-z0-9_\[])",
        RegexOptions.Compiled);
    private static readonly Regex RepeatedInParamsRegex = new(
        @"\bIN\s*\(\s*(?:@\w+|\?)(?:\s*,\s*(?:@\w+|\?)){2,}\s*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex NumericSegmentRegex = new(@"^\d+$", RegexOptions.Compiled);

    private readonly object _sync = new();
    private readonly double[] _durationRing = new double[RingBufferCapacity];
    private readonly Dictionary<string, SlowQueryAccumulator> _slowQueries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EndpointAccumulator> _endpoints = new(StringComparer.OrdinalIgnoreCase);

    private int _ringWriteIndex;
    private int _ringCount;
    private long _totalCommands;
    private long _totalErrors;
    private long _slowQueryCount;
    private double _configuredSlowThresholdMs;

    public DbTelemetryStore(IConfiguration? configuration = null)
    {
        var configured = configuration?.GetValue<double?>("Diagnostics:SlowQueryThresholdMs");
        _configuredSlowThresholdMs = configured is > 0 ? configured.Value : DefaultSlowQueryThresholdMs;
    }

    public double SlowQueryThresholdMs => _configuredSlowThresholdMs;

    public void RecordCommand(
        string? rawSql,
        double durationMs,
        bool isError,
        string? httpMethod = null,
        string? endpointPath = null,
        double? slowThresholdOverrideMs = null)
    {
        var elapsedMs = durationMs >= 0 && !double.IsNaN(durationMs) && !double.IsInfinity(durationMs)
            ? durationMs
            : 0d;
        var threshold = slowThresholdOverrideMs is > 0 ? slowThresholdOverrideMs.Value : _configuredSlowThresholdMs;
        var normalizedSql = NormalizeAndRedactSql(rawSql);
        var normalizedMethod = string.IsNullOrWhiteSpace(httpMethod) ? "BACKGROUND" : httpMethod.Trim().ToUpperInvariant();
        var normalizedPath = string.IsNullOrWhiteSpace(endpointPath) ? "(background)" : NormalizeEndpointPath(endpointPath);
        var now = DateTime.UtcNow;

        lock (_sync)
        {
            _durationRing[_ringWriteIndex] = elapsedMs;
            _ringWriteIndex = (_ringWriteIndex + 1) % RingBufferCapacity;
            if (_ringCount < RingBufferCapacity)
            {
                _ringCount++;
            }

            _totalCommands++;
            if (isError)
            {
                _totalErrors++;
            }

            if (elapsedMs > threshold)
            {
                _slowQueryCount++;
            }

            if (_slowQueries.TryGetValue(normalizedSql, out var acc))
            {
                acc.Occurrences++;
                acc.TotalDurationMs += elapsedMs;
                if (isError) acc.ErrorCount++;
                if (elapsedMs >= acc.MaxDurationMs)
                {
                    acc.MaxDurationMs = elapsedMs;
                    acc.LastEndpointPath = normalizedPath;
                    acc.LastHttpMethod = normalizedMethod;
                    acc.LastOccurredAtUtc = now;
                }
            }
            else
            {
                if (_slowQueries.Count >= MaxTrackedSqlSignatures)
                {
                    EvictFastestQueryLocked();
                }

                _slowQueries[normalizedSql] = new SlowQueryAccumulator
                {
                    NormalizedSql = normalizedSql,
                    MaxDurationMs = elapsedMs,
                    TotalDurationMs = elapsedMs,
                    Occurrences = 1,
                    ErrorCount = isError ? 1 : 0,
                    LastEndpointPath = normalizedPath,
                    LastHttpMethod = normalizedMethod,
                    LastOccurredAtUtc = now
                };
            }
        }
    }

    public void RecordHttpRequest(
        string? httpMethod,
        string? routeOrPath,
        int queryCount,
        double dbDurationMs,
        double totalRequestDurationMs)
    {
        var method = string.IsNullOrWhiteSpace(httpMethod) ? "GET" : httpMethod.Trim().ToUpperInvariant();
        var path = NormalizeEndpointPath(routeOrPath);
        var key = $"{method} {path}";
        var clampedQueries = Math.Max(0, queryCount);
        var clampedDbMs = Math.Max(0d, dbDurationMs);
        var clampedReqMs = Math.Max(0d, totalRequestDurationMs);
        var now = DateTime.UtcNow;

        lock (_sync)
        {
            if (!_endpoints.TryGetValue(key, out var acc))
            {
                if (_endpoints.Count >= MaxTrackedEndpoints)
                {
                    EvictLeastActiveEndpointLocked();
                }

                acc = new EndpointAccumulator(key);
                _endpoints[key] = acc;
            }

            acc.RequestCount++;
            acc.TotalQueries += clampedQueries;
            if (clampedQueries > acc.MaxQueryCount) acc.MaxQueryCount = clampedQueries;
            acc.TotalDbDurationMs += clampedDbMs;
            if (clampedDbMs > acc.MaxDbMs) acc.MaxDbMs = clampedDbMs;
            acc.TotalRequestDurationMs += clampedReqMs;
            acc.LastSeenAtUtc = now;
        }
    }

    public DbTelemetrySnapshot GetSnapshot(double? thresholdOverrideMs = null)
    {
        var threshold = thresholdOverrideMs is > 0 ? thresholdOverrideMs.Value : _configuredSlowThresholdMs;

        double[] samples;
        long totalCommands;
        long totalErrors;
        long slowCount;
        List<SlowQueryEntry> topSlow;
        List<EndpointQueryStat> busiestEndpoints;
        List<EndpointQueryStat> slowestEndpoints;

        lock (_sync)
        {
            totalCommands = _totalCommands;
            totalErrors = _totalErrors;
            slowCount = _slowQueryCount;

            samples = new double[_ringCount];
            Array.Copy(_durationRing, 0, samples, 0, _ringCount);

            topSlow = _slowQueries.Values
                .OrderByDescending(x => x.MaxDurationMs)
                .ThenByDescending(x => x.Occurrences)
                .Take(TopSlowQueryLimit)
                .Select(x => new SlowQueryEntry(
                    x.NormalizedSql,
                    x.LastEndpointPath,
                    x.LastHttpMethod,
                    Math.Round(x.MaxDurationMs, 2),
                    Math.Round(x.TotalDurationMs / Math.Max(1L, x.Occurrences), 2),
                    x.Occurrences,
                    x.ErrorCount,
                    x.LastOccurredAtUtc))
                .ToList();

            var endpointStats = _endpoints.Values
                .Where(e => e.RequestCount > 0)
                .Select(e => new EndpointQueryStat(
                    e.Endpoint,
                    e.RequestCount,
                    e.TotalQueries,
                    Math.Round((double)e.TotalQueries / e.RequestCount, 2),
                    e.MaxQueryCount,
                    Math.Round(e.TotalDbDurationMs / e.RequestCount, 2),
                    Math.Round(e.MaxDbMs, 2),
                    Math.Round(e.TotalRequestDurationMs / e.RequestCount, 2),
                    e.LastSeenAtUtc))
                .ToList();

            busiestEndpoints = endpointStats
                .OrderByDescending(e => e.AvgQueryCount)
                .ThenByDescending(e => e.AvgDbMs)
                .Take(TopEndpointLimit)
                .ToList();

            slowestEndpoints = endpointStats
                .OrderByDescending(e => e.AvgDbMs)
                .ThenByDescending(e => e.AvgQueryCount)
                .Take(TopEndpointLimit)
                .ToList();
        }

        if (samples.Length == 0)
        {
            return new DbTelemetrySnapshot(
                totalCommands,
                0,
                totalErrors,
                0d, 0d, 0d, 0d, 0d,
                threshold,
                slowCount,
                topSlow,
                busiestEndpoints,
                slowestEndpoints);
        }

        Array.Sort(samples);
        var avg = Math.Round(samples.Average(), 2);
        var max = Math.Round(samples[^1], 2);

        return new DbTelemetrySnapshot(
            totalCommands,
            samples.Length,
            totalErrors,
            ComputePercentile(samples, 0.50d),
            ComputePercentile(samples, 0.95d),
            ComputePercentile(samples, 0.99d),
            avg,
            max,
            threshold,
            slowCount,
            topSlow,
            busiestEndpoints,
            slowestEndpoints);
    }

    public void Reset()
    {
        lock (_sync)
        {
            Array.Clear(_durationRing);
            _ringWriteIndex = 0;
            _ringCount = 0;
            _totalCommands = 0;
            _totalErrors = 0;
            _slowQueryCount = 0;
            _slowQueries.Clear();
            _endpoints.Clear();
        }
    }

    public static string NormalizeAndRedactSql(string? rawSql, int maxLength = 500)
    {
        if (string.IsNullOrWhiteSpace(rawSql))
        {
            return string.Empty;
        }

        var collapsed = WhitespaceRegex.Replace(rawSql.Trim(), " ");
        var redacted = SensitiveLiteralRegex.Replace(collapsed, "?");
        redacted = RepeatedInParamsRegex.Replace(redacted, "IN (?, ...)");

        if (redacted.Length <= maxLength)
        {
            return redacted;
        }

        return string.Concat(redacted.AsSpan(0, Math.Max(0, maxLength - 3)), "...");
    }

    public static string NormalizeEndpointPath(string? routeOrPath)
    {
        if (string.IsNullOrWhiteSpace(routeOrPath))
        {
            return "/";
        }

        var cleaned = routeOrPath.Trim();
        var queryIdx = cleaned.IndexOf('?', StringComparison.Ordinal);
        if (queryIdx >= 0)
        {
            cleaned = cleaned[..queryIdx];
        }

        if (!cleaned.StartsWith('/'))
        {
            cleaned = "/" + cleaned;
        }

        // If it already contains route templates like {id}, preserve directly.
        if (cleaned.Contains('{'))
        {
            return cleaned;
        }

        var segments = cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (NumericSegmentRegex.IsMatch(seg))
            {
                segments[i] = "{id}";
            }
            else if (Guid.TryParse(seg, out _))
            {
                segments[i] = "{guid}";
            }
        }

        return segments.Length == 0 ? "/" : "/" + string.Join('/', segments);
    }

    private static double ComputePercentile(double[] sortedSamples, double percentile)
    {
        if (sortedSamples.Length == 0)
        {
            return 0d;
        }

        var rank = (int)Math.Ceiling(percentile * sortedSamples.Length) - 1;
        var index = Math.Clamp(rank, 0, sortedSamples.Length - 1);
        return Math.Round(sortedSamples[index], 2);
    }

    private void EvictFastestQueryLocked()
    {
        string? victimKey = null;
        var lowestMax = double.MaxValue;
        foreach (var kvp in _slowQueries)
        {
            if (kvp.Value.MaxDurationMs < lowestMax)
            {
                lowestMax = kvp.Value.MaxDurationMs;
                victimKey = kvp.Key;
            }
        }

        if (victimKey != null)
        {
            _slowQueries.Remove(victimKey);
        }
    }

    private void EvictLeastActiveEndpointLocked()
    {
        string? victimKey = null;
        var lowestCount = long.MaxValue;
        foreach (var kvp in _endpoints)
        {
            if (kvp.Value.RequestCount < lowestCount)
            {
                lowestCount = kvp.Value.RequestCount;
                victimKey = kvp.Key;
            }
        }

        if (victimKey != null)
        {
            _endpoints.Remove(victimKey);
        }
    }

    private sealed class SlowQueryAccumulator
    {
        public string NormalizedSql { get; init; } = string.Empty;
        public double MaxDurationMs { get; set; }
        public double TotalDurationMs { get; set; }
        public long Occurrences { get; set; }
        public long ErrorCount { get; set; }
        public string LastEndpointPath { get; set; } = string.Empty;
        public string LastHttpMethod { get; set; } = string.Empty;
        public DateTime LastOccurredAtUtc { get; set; }
    }

    private sealed class EndpointAccumulator
    {
        public EndpointAccumulator(string endpoint)
        {
            Endpoint = endpoint;
        }

        public string Endpoint { get; }
        public long RequestCount { get; set; }
        public long TotalQueries { get; set; }
        public int MaxQueryCount { get; set; }
        public double TotalDbDurationMs { get; set; }
        public double MaxDbMs { get; set; }
        public double TotalRequestDurationMs { get; set; }
        public DateTime LastSeenAtUtc { get; set; }
    }
}
