using Application.Configuration;
using Microsoft.Extensions.Caching.Memory;

namespace Presentation.Helpers;

/// <summary>
/// Thread-safe per-user/per-endpoint idempotency executor backed by L1 IMemoryCache
/// and optional L2 IRedisCacheService. Never caches thrown exceptions so retries succeed.
/// </summary>
public static class IdempotencyHelper
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(10);
    private static readonly Dictionary<string, LockEntry> Locks = new(StringComparer.Ordinal);

    private sealed class LockEntry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int RefCount { get; set; }
    }

    public static string BuildCacheKey(string scope, string? userId, string idempotencyKey)
    {
        var trimmedKey = idempotencyKey.Trim();
        var trimmedUser = userId?.Trim();
        return string.IsNullOrWhiteSpace(trimmedUser)
            ? $"idempotency:{scope}:{trimmedKey}"
            : $"idempotency:{scope}:{trimmedUser}:{trimmedKey}";
    }

    public static async Task<T> ExecuteAsync<T>(
        string scope,
        string? userId,
        string? rawIdempotencyKey,
        Func<Task<T>> operation,
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache = null,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default) where T : class
    {
        var idempotencyKey = rawIdempotencyKey?.Trim();
        if (string.IsNullOrEmpty(idempotencyKey))
        {
            return await operation();
        }

        var cacheKey = BuildCacheKey(scope, userId, idempotencyKey);
        var effectiveTtl = ttl ?? DefaultTtl;

        if (memoryCache != null && memoryCache.TryGetValue<T>(cacheKey, out var cached) && cached != null)
        {
            return cached;
        }

        if (redisCache != null)
        {
            var redisCached = await redisCache.GetCachedDataAsync<T>(cacheKey);
            if (redisCached != null)
            {
                memoryCache?.Set(cacheKey, redisCached, effectiveTtl);
                return redisCached;
            }
        }

        LockEntry lockEntry;
        lock (Locks)
        {
            if (!Locks.TryGetValue(cacheKey, out lockEntry!))
            {
                lockEntry = new LockEntry();
                Locks[cacheKey] = lockEntry;
            }
            lockEntry.RefCount++;
        }

        var acquired = false;
        try
        {
            await lockEntry.Semaphore.WaitAsync(cancellationToken);
            acquired = true;

            if (memoryCache != null && memoryCache.TryGetValue<T>(cacheKey, out cached) && cached != null)
            {
                return cached;
            }

            if (redisCache != null)
            {
                var redisCached = await redisCache.GetCachedDataAsync<T>(cacheKey);
                if (redisCached != null)
                {
                    memoryCache?.Set(cacheKey, redisCached, effectiveTtl);
                    return redisCached;
                }
            }

            var created = await operation();
            memoryCache?.Set(cacheKey, created, effectiveTtl);
            if (redisCache != null)
            {
                await redisCache.SetCachedDataAsync(cacheKey, created, effectiveTtl);
            }

            return created;
        }
        finally
        {
            if (acquired)
            {
                lockEntry.Semaphore.Release();
            }

            lock (Locks)
            {
                lockEntry.RefCount--;
                if (lockEntry.RefCount == 0)
                {
                    Locks.Remove(cacheKey);
                }
            }
        }
    }
}
