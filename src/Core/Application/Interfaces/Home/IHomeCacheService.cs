using Application.Common;

namespace Application.Interfaces;

public interface IHomeCacheService
{
    string NormalizeDevice(string? device);
    string GetCacheKey(string? device);
    bool TryGet<T>(string? device, out T? value);
    void Set<T>(string? device, T value, TimeSpan? ttl = null);
    void Invalidate();

    Task<T?> GetAsync<T>(string? device)
        => Task.FromResult(TryGet<T>(device, out var value) ? value : default);

    Task SetAsync<T>(string? device, T value, TimeSpan? l1Ttl = null, TimeSpan? l2Ttl = null)
    {
        Set(device, value, l1Ttl);
        return Task.CompletedTask;
    }

    Task ClearDistributedAsync() => Task.CompletedTask;

    async Task InvalidateAsync(CancellationToken cancellationToken = default)
    {
        Invalidate();
        await ClearDistributedAsync();
    }

    Task<HomeCacheEnvelope?> GetEnvelopeAsync(string? device, CancellationToken cancellationToken = default)
        => Task.FromResult<HomeCacheEnvelope?>(null);

    async Task<HomeCacheEnvelope> GetOrCreateEnvelopeAsync(
        string? device,
        Func<CancellationToken, Task<HomeIndexDto>> factory,
        CancellationToken cancellationToken = default)
    {
        if (TryGet<HomeCacheEnvelope>(device, out var cachedEnvelope) && cachedEnvelope is not null)
        {
            return cachedEnvelope.EnsureEncoded();
        }

        if (TryGet<HomeIndexDto>(device, out var legacyCached) && legacyCached is not null)
        {
            var wrapped = HomeCacheEnvelope.Create(legacyCached, DateTimeOffset.UtcNow);
            Set(device, wrapped);
            return wrapped;
        }

        var payload = await factory(cancellationToken);
        var envelope = HomeCacheEnvelope.Create(payload, DateTimeOffset.UtcNow);
        await SetAsync(device, envelope);
        return envelope;
    }

    Task<HomeCacheEnvelope> RefreshAsync(string? device, CancellationToken cancellationToken = default)
        => Task.FromException<HomeCacheEnvelope>(new NotSupportedException("RefreshAsync is not implemented."));

    async Task<(HomeCacheEnvelope Desktop, HomeCacheEnvelope Mobile)> RefreshSnapshotsAsync(
        CancellationToken cancellationToken = default)
    {
        var desktop = await RefreshAsync("desktop", cancellationToken);
        var mobile = await RefreshAsync("mobile", cancellationToken);
        return (desktop, mobile);
    }
}
