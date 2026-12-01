using System.Text.Json;
using Application.Interfaces;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Caching;

/// <summary>
/// Hybrid L1 (IMemoryCache) + L2 (Redis IDistributedCache) cache for store-panel
/// analytics summary responses (5-15 minute TTL, default 10 minutes).
/// Uses an atomic version epoch so scheduled rollups invalidate all dashboard keys in O(1).
/// </summary>
public sealed class ActivityAnalyticsCache : IActivityAnalyticsCache
{
    public const int DefaultCacheMinutes = 10;
    public const int MinCacheMinutes = 5;
    public const int MaxCacheMinutes = 15;

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IMemoryCache _memoryCache;
    private readonly IDistributedCache? _distributedCache;
    private readonly ILogger<ActivityAnalyticsCache> _logger;
    private long _version = 1;

    public ActivityAnalyticsCache(
        IMemoryCache memoryCache,
        ILogger<ActivityAnalyticsCache> logger,
        IDistributedCache? distributedCache = null,
        IConfiguration? configuration = null)
    {
        _memoryCache = memoryCache;
        _logger = logger;
        _distributedCache = distributedCache;

        var configuredMinutes = configuration?.GetValue<int?>("ActivityTracking:AnalyticsCacheMinutes") ?? DefaultCacheMinutes;
        CacheDuration = TimeSpan.FromMinutes(Math.Clamp(configuredMinutes, MinCacheMinutes, MaxCacheMinutes));
    }

    public TimeSpan CacheDuration { get; }

    public async Task<T> GetOrCreateAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(factory);

        var versionedKey = BuildVersionedKey(key);

        // L1: In-process IMemoryCache (< 0.1ms)
        if (_memoryCache.TryGetValue(versionedKey, out T? cachedL1) && cachedL1 is not null)
        {
            return cachedL1;
        }

        // L2: Distributed Redis cache (shared across instances)
        if (_distributedCache is not null)
        {
            try
            {
                var json = await _distributedCache.GetStringAsync(versionedKey, cancellationToken);
                if (!string.IsNullOrEmpty(json))
                {
                    var cachedL2 = JsonSerializer.Deserialize<T>(json, SerializerOptions);
                    if (cachedL2 is not null)
                    {
                        _memoryCache.Set(versionedKey, cachedL2, new MemoryCacheEntryOptions
                        {
                            AbsoluteExpirationRelativeToNow = CacheDuration
                        });
                        return cachedL2;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Redis L2 read skipped for analytics key {Key}; falling back to rollup query.", versionedKey);
            }
        }

        var computed = await factory(cancellationToken);

        _memoryCache.Set(versionedKey, computed, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = CacheDuration
        });

        if (_distributedCache is not null)
        {
            try
            {
                var payload = JsonSerializer.Serialize(computed, SerializerOptions);
                await _distributedCache.SetStringAsync(
                    versionedKey,
                    payload,
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheDuration },
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Redis L2 write skipped for analytics key {Key}; L1 memory cache remains active.", versionedKey);
            }
        }

        return computed;
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _version);
    }

    private string BuildVersionedKey(string key)
    {
        var ver = Interlocked.Read(ref _version);
        return $"activity:analytics:v{ver}:{key}";
    }
}
