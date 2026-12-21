namespace Infrastructure.Caching;

using System;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Application.Configuration;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

public class RedisCacheService : IRedisCacheService
{
    public static readonly TimeSpan CircuitBreakDuration = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    private readonly IDistributedCache _cache;
    private readonly ILogger<RedisCacheService> _logger;
    private readonly TimeProvider _timeProvider;
    private long _circuitOpenUntilUtcTicks;

    public RedisCacheService(
        IDistributedCache cache,
        ILogger<RedisCacheService> logger,
        TimeProvider? timeProvider = null)
    {
        _cache = cache;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public bool IsCircuitOpen => _timeProvider.GetUtcNow().UtcTicks < Interlocked.Read(ref _circuitOpenUntilUtcTicks);

    public async Task<T?> GetCachedDataAsync<T>(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            _logger.LogWarning("Cache read was skipped because the provided key was empty.");
            return default;
        }

        if (IsCircuitOpen)
        {
            return default;
        }

        try
        {
            var data = await _cache.GetStringAsync(key);
            ResetCircuit();
            return string.IsNullOrWhiteSpace(data) ? default : JsonSerializer.Deserialize<T>(data, JsonOptions);
        }
        catch (JsonException exception)
        {
            _logger.LogWarning(exception,
                "Cached value for key '{CacheKey}' could not be deserialized. The cache entry will be ignored.",
                key);
            return default;
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException or SocketException)
        {
            TripCircuit(exception, "read", key);
            return default;
        }
    }

    public async Task SetCachedDataAsync<T>(string key, T data, TimeSpan expiration)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            _logger.LogWarning("Cache write was skipped because the provided key was empty.");
            return;
        }

        if (expiration <= TimeSpan.Zero)
        {
            _logger.LogWarning("Cache write was skipped for key '{CacheKey}' because the expiration must be positive.", key);
            return;
        }

        if (IsCircuitOpen)
        {
            return;
        }

        try
        {
            var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = expiration };
            await _cache.SetStringAsync(key, JsonSerializer.Serialize(data, JsonOptions), options);
            ResetCircuit();
        }
        catch (JsonException exception)
        {
            _logger.LogWarning(exception,
                "Cache write failed for key '{CacheKey}' because value could not be serialized.",
                key);
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException or SocketException)
        {
            TripCircuit(exception, "write", key);
        }
    }

    public async Task RemoveCachedDataAsync(string Key)
    {
        if (string.IsNullOrWhiteSpace(Key))
        {
            _logger.LogWarning("Cache removal was skipped because the provided key was empty.");
            return;
        }

        if (IsCircuitOpen)
        {
            return;
        }

        try
        {
            await _cache.RemoveAsync(Key);
            ResetCircuit();
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException or SocketException)
        {
            TripCircuit(exception, "removal", Key);
        }
    }

    private void TripCircuit(Exception exception, string operation, string key)
    {
        var openUntil = _timeProvider.GetUtcNow().Add(CircuitBreakDuration).UtcTicks;
        Interlocked.Exchange(ref _circuitOpenUntilUtcTicks, openUntil);
        _logger.LogWarning(exception,
            "Cache {Operation} failed for key '{CacheKey}'. Opening Redis circuit breaker for {DurationSeconds}s.",
            operation,
            key,
            CircuitBreakDuration.TotalSeconds);
    }

    private void ResetCircuit()
    {
        if (Interlocked.Read(ref _circuitOpenUntilUtcTicks) != 0)
        {
            Interlocked.Exchange(ref _circuitOpenUntilUtcTicks, 0);
        }
    }
}
