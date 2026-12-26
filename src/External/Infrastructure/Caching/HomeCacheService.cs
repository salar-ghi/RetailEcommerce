using System.Collections.Concurrent;
using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Infrastructure.Caching;

public sealed class HomeCacheService : IHomeCacheService, IDisposable
{
    public const string DesktopCacheKey = "home:index:desktop";
    public const string MobileCacheKey = "home:index:mobile";
    public const string DefaultCacheKey = "home:index:default";

    public static readonly TimeSpan DefaultL1Ttl = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan SoftFreshWindow = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DefaultL2Ttl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DefaultPreWarmDebounce = TimeSpan.FromMilliseconds(350);

    private static readonly TimeSpan BackgroundRefreshTimeout = TimeSpan.FromSeconds(30);
    private static readonly string[] AllCacheKeys = [DesktopCacheKey, MobileCacheKey, DefaultCacheKey];
    private static readonly string[] WarmDevices = ["desktop", "mobile"];

    private readonly IMemoryCache _memoryCache;
    private readonly IRedisCacheService? _redisCache;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HomeCacheService> _logger;
    private readonly TimeSpan _preWarmDebounceDelay;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _deviceLocks =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _swrInFlight =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _preWarmLock = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private CancellationTokenSource? _preWarmDebounceCts;
    private long _generation;
    private volatile bool _disposed;

    public HomeCacheService(
        IMemoryCache memoryCache,
        IRedisCacheService? redisCache = null,
        IServiceScopeFactory? scopeFactory = null,
        TimeProvider? timeProvider = null,
        ILogger<HomeCacheService>? logger = null,
        TimeSpan? preWarmDebounceDelay = null)
    {
        _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
        _redisCache = redisCache;
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<HomeCacheService>.Instance;
        _preWarmDebounceDelay = preWarmDebounceDelay ?? DefaultPreWarmDebounce;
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
        var key = GetCacheKey(device);
        if (_memoryCache.TryGetValue(key, out value))
        {
            return true;
        }

        if (typeof(T) == typeof(HomeIndexDto) &&
            _memoryCache.TryGetValue<HomeCacheEnvelope>(key, out var envelope) &&
            envelope?.Payload is T typedPayload)
        {
            value = typedPayload;
            return true;
        }

        value = default;
        return false;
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
        if (TryGet<T>(device, out var l1Value) && l1Value is not null)
        {
            return l1Value;
        }

        if (_redisCache == null)
        {
            return default;
        }

        var key = GetCacheKey(device);
        var l2Value = await _redisCache.GetCachedDataAsync<T>(key);
        if (l2Value is not null)
        {
            Set(device, l2Value, DefaultL1Ttl);
            return l2Value;
        }

        if (typeof(T) == typeof(HomeIndexDto))
        {
            var l2Envelope = await _redisCache.GetCachedDataAsync<HomeCacheEnvelope>(key);
            if (l2Envelope?.Payload is T typedPayload)
            {
                Set(device, l2Envelope, DefaultL1Ttl);
                return typedPayload;
            }
        }

        return default;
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

    public Task<HomeCacheEnvelope?> GetEnvelopeAsync(string? device, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = GetCacheKey(device);

        if (_memoryCache.TryGetValue<HomeCacheEnvelope>(key, out var envelope) && envelope is not null)
        {
            return Task.FromResult<HomeCacheEnvelope?>(envelope);
        }

        return Task.FromResult<HomeCacheEnvelope?>(null);
    }

    public async Task<HomeCacheEnvelope> GetOrCreateEnvelopeAsync(
        string? device,
        Func<CancellationToken, Task<HomeIndexDto>> factory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(factory);

        var normalizedDevice = NormalizeDevice(device);
        var key = GetCacheKey(normalizedDevice);

        // L1 fast path: zero locks, zero hashing, zero Redis, zero SQL
        if (_memoryCache.TryGetValue<HomeCacheEnvelope>(key, out var l1Envelope) &&
            l1Envelope?.Payload is not null &&
            !string.IsNullOrWhiteSpace(l1Envelope.ETag))
        {
            if (IsStale(l1Envelope))
            {
                TriggerBackgroundRefresh(normalizedDevice);
            }

            return l1Envelope;
        }

        var deviceLock = _deviceLocks.GetOrAdd(normalizedDevice, _ => new SemaphoreSlim(1, 1));
        await deviceLock.WaitAsync(cancellationToken);
        try
        {
            // Double-check L1 after acquiring singleflight lock
            if (_memoryCache.TryGetValue<HomeCacheEnvelope>(key, out var l1AfterWait) &&
                l1AfterWait?.Payload is not null &&
                !string.IsNullOrWhiteSpace(l1AfterWait.ETag))
            {
                if (IsStale(l1AfterWait))
                {
                    TriggerBackgroundRefresh(normalizedDevice);
                }

                return l1AfterWait;
            }

            var startGen = Interlocked.Read(ref _generation);

            // Check L2 Redis before falling back to SQL
            if (_redisCache != null)
            {
                var l2Envelope = await _redisCache.GetCachedDataAsync<HomeCacheEnvelope>(key);
                if (l2Envelope?.Payload is not null && !string.IsNullOrWhiteSpace(l2Envelope.ETag))
                {
                    if (Interlocked.Read(ref _generation) == startGen)
                    {
                        Set(normalizedDevice, l2Envelope, DefaultL1Ttl);
                        if (IsStale(l2Envelope))
                        {
                            TriggerBackgroundRefresh(normalizedDevice);
                        }
                    }

                    return l2Envelope;
                }
            }

            var payload = await factory(cancellationToken);
            var envelope = BuildEnvelope(payload);

            if (Interlocked.Read(ref _generation) == startGen)
            {
                await SetAsync(normalizedDevice, envelope, DefaultL1Ttl, DefaultL2Ttl);
            }

            return envelope;
        }
        finally
        {
            deviceLock.Release();
        }
    }

    public async Task<HomeCacheEnvelope> RefreshAsync(string? device, CancellationToken cancellationToken = default)
    {
        if (_scopeFactory == null)
        {
            throw new InvalidOperationException("IServiceScopeFactory is required to refresh home cache snapshots.");
        }

        var normalizedDevice = NormalizeDevice(device);
        var deviceLock = _deviceLocks.GetOrAdd(normalizedDevice, _ => new SemaphoreSlim(1, 1));

        await deviceLock.WaitAsync(cancellationToken);
        try
        {
            var startGen = Interlocked.Read(ref _generation);
            var payload = await BuildPayloadInScopeAsync(normalizedDevice, cancellationToken);
            var envelope = BuildEnvelope(payload);

            if (Interlocked.Read(ref _generation) == startGen && !_disposed)
            {
                await SetAsync(normalizedDevice, envelope, DefaultL1Ttl, DefaultL2Ttl);
            }

            return envelope;
        }
        finally
        {
            deviceLock.Release();
        }
    }

    public void Invalidate()
    {
        Interlocked.Increment(ref _generation);
        ClearMemoryKeys();

        if (_redisCache != null)
        {
            var clearTask = ClearDistributedAsync();
            if (!clearTask.IsCompleted)
            {
                _ = ObserveBackgroundTaskAsync(clearTask, "Redis cache invalidation");
            }
        }

        ScheduleDebouncedPreWarm();
    }

    public async Task InvalidateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _generation);
        ClearMemoryKeys();

        await ClearDistributedAsync();
        ScheduleDebouncedPreWarm();
    }

    public async Task ClearDistributedAsync()
    {
        if (_redisCache == null)
        {
            return;
        }

        foreach (var key in AllCacheKeys)
        {
            await _redisCache.RemoveCachedDataAsync(key);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_preWarmLock)
        {
            if (_preWarmDebounceCts != null)
            {
                _preWarmDebounceCts.Cancel();
                _preWarmDebounceCts.Dispose();
                _preWarmDebounceCts = null;
            }
        }

        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }

    private void ClearMemoryKeys()
    {
        foreach (var key in AllCacheKeys)
        {
            _memoryCache.Remove(key);
        }
    }

    private bool IsStale(HomeCacheEnvelope envelope)
    {
        return (_timeProvider.GetUtcNow() - envelope.RefreshedAtUtc) >= SoftFreshWindow;
    }

    private HomeCacheEnvelope BuildEnvelope(HomeIndexDto payload)
    {
        var eTag = ETagHelper.ComputeETag(payload);
        return new HomeCacheEnvelope(payload, eTag, _timeProvider.GetUtcNow());
    }

    private async Task<HomeIndexDto> BuildPayloadInScopeAsync(string normalizedDevice, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory!.CreateScope();
        var homeService = scope.ServiceProvider.GetRequiredService<IHomeService>();
        return await homeService.BuildHomeIndexAsync(normalizedDevice, cancellationToken);
    }

    private void TriggerBackgroundRefresh(string normalizedDevice)
    {
        if (_scopeFactory == null || _disposed)
        {
            return;
        }

        if (!_swrInFlight.TryAdd(normalizedDevice, 1))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (_disposed)
                {
                    return;
                }

                var key = GetCacheKey(normalizedDevice);
                var deviceLock = _deviceLocks.GetOrAdd(normalizedDevice, _ => new SemaphoreSlim(1, 1));
                await deviceLock.WaitAsync(_disposeCts.Token);
                try
                {
                    if (_disposed)
                    {
                        return;
                    }

                    // Skip DB work if another refresh/prewarm already made L1 fresh
                    if (_memoryCache.TryGetValue<HomeCacheEnvelope>(key, out var current) &&
                        current is not null &&
                        !IsStale(current))
                    {
                        return;
                    }

                    var startGen = Interlocked.Read(ref _generation);
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                    timeoutCts.CancelAfter(BackgroundRefreshTimeout);

                    var payload = await BuildPayloadInScopeAsync(normalizedDevice, timeoutCts.Token);
                    var envelope = BuildEnvelope(payload);

                    if (!_disposed && Interlocked.Read(ref _generation) == startGen)
                    {
                        await SetAsync(normalizedDevice, envelope, DefaultL1Ttl, DefaultL2Ttl);
                    }
                }
                finally
                {
                    deviceLock.Release();
                }
            }
            catch (OperationCanceledException) when (_disposed)
            {
                // Expected during shutdown/disposal
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Background SWR refresh failed for home device '{Device}'.", normalizedDevice);
            }
            finally
            {
                _swrInFlight.TryRemove(normalizedDevice, out _);
            }
        });
    }

    private void ScheduleDebouncedPreWarm()
    {
        if (_scopeFactory == null || _disposed)
        {
            return;
        }

        CancellationTokenSource debounceCts;
        lock (_preWarmLock)
        {
            if (_disposed)
            {
                return;
            }

            if (_preWarmDebounceCts != null)
            {
                _preWarmDebounceCts.Cancel();
                _preWarmDebounceCts.Dispose();
            }

            _preWarmDebounceCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            debounceCts = _preWarmDebounceCts;
        }

        var token = debounceCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (_preWarmDebounceDelay > TimeSpan.Zero)
                {
                    await Task.Delay(_preWarmDebounceDelay, token);
                }

                if (token.IsCancellationRequested || _disposed)
                {
                    return;
                }

                await Task.WhenAll(WarmDevices.Select(device => PreWarmDeviceSafeAsync(device, token)));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _disposed)
            {
                // Debounced by a newer invalidation or shutdown
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Debounced home cache pre-warm failed.");
            }
        });
    }

    private async Task PreWarmDeviceSafeAsync(string device, CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(BackgroundRefreshTimeout);

            await GetOrCreateEnvelopeAsync(
                device,
                ct => BuildPayloadInScopeAsync(device, ct),
                timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposed)
        {
            // Ignore cancellation
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Debounced pre-warm failed for home device '{Device}'.", device);
        }
    }

    private async Task ObserveBackgroundTaskAsync(Task task, string operationName)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Background {OperationName} failed.", operationName);
        }
    }
}
