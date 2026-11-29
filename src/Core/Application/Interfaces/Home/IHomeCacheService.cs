namespace Application.Interfaces;

public interface IHomeCacheService
{
    string NormalizeDevice(string? device);
    string GetCacheKey(string? device);
    bool TryGet<T>(string? device, out T? value);
    void Set<T>(string? device, T value, TimeSpan? ttl = null);
    void Invalidate();
}
