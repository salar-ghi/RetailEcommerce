using System.Data;
using System.Diagnostics;
using Application.Configuration;
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Presentation.Helpers;

namespace Presentation.Controllers;

public sealed record DbMetricsResponseDto(
    DateTime CheckedAtUtc,
    double MinRttMs,
    double AvgRttMs,
    double MaxRttMs,
    IReadOnlyList<double> SampleRttMs,
    string NetworkAssessment,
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
    IReadOnlyList<EndpointQueryStat> SlowestEndpointsByDbTime,
    string RedisStatus);

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin,Developer")]
[PrivateNoStore]
public sealed class DiagnosticsController : ControllerBase
{
    private const int RttSampleCount = 5;

    private readonly AppDbContext _dbContext;
    private readonly DbTelemetryStore _telemetryStore;
    private readonly IDistributedCache _distributedCache;
    private readonly IConfiguration _configuration;
    private readonly IRedisCacheService? _redisCacheService;

    public DiagnosticsController(
        AppDbContext dbContext,
        DbTelemetryStore telemetryStore,
        IDistributedCache distributedCache,
        IConfiguration configuration,
        IRedisCacheService? redisCacheService = null)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _telemetryStore = telemetryStore ?? throw new ArgumentNullException(nameof(telemetryStore));
        _distributedCache = distributedCache ?? throw new ArgumentNullException(nameof(distributedCache));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _redisCacheService = redisCacheService;
    }

    [HttpGet("db-metrics")]
    public async Task<ActionResult<DbMetricsResponseDto>> GetDbMetrics(CancellationToken cancellationToken)
    {
        var (minRtt, avgRtt, maxRtt, samples, assessment) = await MeasureDatabaseRttAsync(cancellationToken);

        var configuredThreshold = _configuration.GetValue<double?>("Diagnostics:SlowQueryThresholdMs");
        var thresholdMs = configuredThreshold is > 0
            ? configuredThreshold.Value
            : _telemetryStore.SlowQueryThresholdMs;

        var snapshot = _telemetryStore.GetSnapshot(thresholdMs);
        var redisStatus = ResolveRedisStatus();

        return Ok(new DbMetricsResponseDto(
            CheckedAtUtc: DateTime.UtcNow,
            MinRttMs: minRtt,
            AvgRttMs: avgRtt,
            MaxRttMs: maxRtt,
            SampleRttMs: samples,
            NetworkAssessment: assessment,
            TotalQueriesTracked: snapshot.TotalQueriesTracked,
            BufferedQueryCount: snapshot.BufferedQueryCount,
            TotalErrorCount: snapshot.TotalErrorCount,
            P50Ms: snapshot.P50Ms,
            P95Ms: snapshot.P95Ms,
            P99Ms: snapshot.P99Ms,
            AvgMs: snapshot.AvgMs,
            MaxMs: snapshot.MaxMs,
            SlowQueryThresholdMs: snapshot.SlowQueryThresholdMs,
            SlowQueryCount: snapshot.SlowQueryCount,
            TopSlowQueries: snapshot.TopSlowQueries,
            BusiestEndpointsByQueryCount: snapshot.BusiestEndpointsByQueryCount,
            SlowestEndpointsByDbTime: snapshot.SlowestEndpointsByDbTime,
            RedisStatus: redisStatus));
    }

    [HttpPost("db-metrics/reset")]
    public IActionResult ResetDbMetrics()
    {
        _telemetryStore.Reset();
        return Ok(new
        {
            message = "Database telemetry counters and query buffers have been reset.",
            resetAtUtc = DateTime.UtcNow
        });
    }

    public static string AssessNetworkRtt(double avgRttMs)
    {
        if (avgRttMs < 2.0d)
        {
            return "Co-located (<2ms)";
        }

        if (avgRttMs <= 15.0d)
        {
            return "Same-region (2-15ms)";
        }

        if (avgRttMs <= 30.0d)
        {
            return "Regional WAN (15-30ms) — consider co-locating for chatty flows";
        }

        return "Cross-provider WAN (>30ms) — consider moving SQL Server closer";
    }

    private async Task<(double MinMs, double AvgMs, double MaxMs, double[] Samples, string Assessment)> MeasureDatabaseRttAsync(
        CancellationToken cancellationToken)
    {
        if (!_dbContext.Database.IsRelational())
        {
            return (0d, 0d, 0d, Array.Empty<double>(), "In-memory test database");
        }

        var connection = _dbContext.Database.GetDbConnection();
        var openedHere = false;

        try
        {
            if (connection.State != ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken);
                openedHere = true;
            }

            var samples = new double[RttSampleCount];
            for (var i = 0; i < RttSampleCount; i++)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT 1";
                var startedAt = Stopwatch.GetTimestamp();
                _ = await command.ExecuteScalarAsync(cancellationToken);
                samples[i] = Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds, 3);
            }

            var minMs = Math.Round(samples.Min(), 3);
            var avgMs = Math.Round(samples.Average(), 3);
            var maxMs = Math.Round(samples.Max(), 3);

            return (minMs, avgMs, maxMs, samples, AssessNetworkRtt(avgMs));
        }
        finally
        {
            if (openedHere && connection.State == ConnectionState.Open)
            {
                await connection.CloseAsync();
            }
        }
    }

    private string ResolveRedisStatus()
    {
        if (_distributedCache is MemoryDistributedCache)
        {
            return "memory fallback";
        }

        if (_redisCacheService is RedisCacheService redisCache && redisCache.IsCircuitOpen)
        {
            return "circuit-open";
        }

        return "connected";
    }
}
