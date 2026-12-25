using Application.Configuration;
using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.Caching;

public class HomeCacheService : IHomeCacheService
{
    public const string DesktopCacheKey = "home:index:desktop";
    public const string MobileCacheKey = "home:index:mobile";

    private static readonly TimeSpan DefaultL1Ttl = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DefaultL2Ttl = TimeSpan.FromMinutes(10);

    private readonly IMemoryCache _memoryCache;
    private readonly IRedisCacheService? _redisCache;

    public HomeCacheService(IMemoryCache memoryCache, IRedisCacheService? redisCache = null)
    {
        _memoryCache = memoryCache;
        _redisCache = redisCache;
    }

    public string NormalizeDevice(string? device)
    {
        return string.Equals(device?.Trim(), "mobile", StringComparison.OrdinalIgnoreCase)
            ? "mobile"
            : "desktop";
    }

    public string GetCacheKey(string? device)
    {
        return NormalizeDevice(device) == "mobile" ? MobileCacheKey : DesktopCacheKey;
    }

    public bool TryGet<T>(string? device, out T? value)
    {
        return _memoryCache.TryGetValue(GetCacheKey(device), out value);
    }

    public void Set<T>(string? device, T value, TimeSpan? ttl = null)
    {
        var options = new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ttl ?? DefaultL1Ttl
        };

        _memoryCache.Set(GetCacheKey(device), value, options);
    }

    public async Task<T?> GetAsync<T>(string? device)
    {
        var key = GetCacheKey(device);
        if (_memoryCache.TryGetValue<T>(key, out var l1Value) && l1Value is not null)
        {
            return l1Value;
        }

        if (_redisCache == null)
        {
            return default;
        }

        var l2Value = await _redisCache.GetCachedDataAsync<T>(key);
        if (l2Value is not null)
        {
            Set(device, l2Value, DefaultL1Ttl);
        }

        return l2Value;
    }

    public async Task SetAsync<T>(string? device, T value, TimeSpan? l1Ttl = null, TimeSpan? l2Ttl = null)
    {
        var key = GetCacheKey(device);
        Set(device, value, l1Ttl ?? DefaultL1Ttl);

        if (_redisCache != null)
        {
            await _redisCache.SetCachedDataAsync(key, value, l2Ttl ?? DefaultL2Ttl);
        }
    }

    public void Invalidate()
    {
        _memoryCache.Remove(DesktopCacheKey);
        _memoryCache.Remove(MobileCacheKey);
    }

    public async Task ClearDistributedAsync()
    {
        if (_redisCache == null)
        {
            return;
        }

        await _redisCache.RemoveCachedDataAsync(DesktopCacheKey);
        await _redisCache.RemoveCachedDataAsync(MobileCacheKey);
    }
}
