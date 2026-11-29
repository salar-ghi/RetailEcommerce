using Microsoft.Extensions.Caching.Memory;

namespace Infrastructure.Caching;

public class HomeCacheService : IHomeCacheService
{
    public const string DesktopCacheKey = "home:index:desktop";
    public const string MobileCacheKey = "home:index:mobile";

    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(3);

    private readonly IMemoryCache _memoryCache;

    public HomeCacheService(IMemoryCache memoryCache)
    {
        _memoryCache = memoryCache;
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
            AbsoluteExpirationRelativeToNow = ttl ?? DefaultTtl
        };

        _memoryCache.Set(GetCacheKey(device), value, options);
    }

    public void Invalidate()
    {
        _memoryCache.Remove(DesktopCacheKey);
        _memoryCache.Remove(MobileCacheKey);
    }
}
