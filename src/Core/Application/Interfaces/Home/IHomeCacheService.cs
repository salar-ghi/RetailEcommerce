namespace Application.Interfaces;

public interface IHomeCacheService
{
    string NormalizeDevice(string? device);
    string GetCacheKey(string? device);
    bool TryGet<T>(string? device, out T? value);
    void Set<T>(string? device, T value, TimeSpan? ttl = null);
    void Invalidate();

    async Task<T?> GetAsync<T>(string? device)
    {
        return TryGet<T>(device, out var value) ? value : default;
    }

    Task SetAsync<T>(string? device, T value, TimeSpan? l1Ttl = null, TimeSpan? l2Ttl = null)
    {
        Set(device, value, l1Ttl);
        return Task.CompletedTask;
    }

    Task ClearDistributedAsync() => Task.CompletedTask;
}
