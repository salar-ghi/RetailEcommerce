using System.Collections.Concurrent;
using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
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
    public static readonly TimeSpan SharedBuildTimeout = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan BackgroundRefreshTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RedisOpTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly string[] AllCacheKeys = [DesktopCacheKey, MobileCacheKey, DefaultCacheKey];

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
    private readonly CancellationTokenRegistration _appStoppingRegistration;
    private CancellationTokenSource? _preWarmDebounceCts;
    private long _generation;
    private volatile bool _disposed;

    public HomeCacheService(
        IMemoryCache memoryCache,
        IRedisCacheService? redisCache = null,
        IServiceScopeFactory? scopeFactory = null,
        TimeProvider? timeProvider = null,
        ILogger<HomeCacheService>? logger = null,
        TimeSpan? preWarmDebounceDelay = null,
        IHostApplicationLifetime? appLifetime = null)
    {
        _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
        _redisCache = redisCache;
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<HomeCacheService>.Instance;
        _preWarmDebounceDelay = preWarmDebounceDelay ?? DefaultPreWarmDebounce;

        if (appLifetime != null)
        {
            _appStoppingRegistration = appLifetime.ApplicationStopping.Register(() =>
            {
                try
                {
                    _disposeCts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed
                }
            });
        }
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
        var l2Value = await TryReadFromRedisBoundedAsync<T>(key);
        if (l2Value is not null)
        {
            Set(device, l2Value, DefaultL1Ttl);
            return l2Value;
        }

        if (typeof(T) == typeof(HomeIndexDto))
        {
            var l2Envelope = await TryReadFromRedisBoundedAsync<HomeCacheEnvelope>(key);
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
            await WriteToRedisBoundedAsync(
                _redisCache.SetCachedDataAsync(key, value, l2Ttl ?? DefaultL2Ttl),
                $"Redis write for '{key}'");
        }
    }

    public Task<HomeCacheEnvelope?> GetEnvelopeAsync(string? device, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = GetCacheKey(device);

        if (_memoryCache.TryGetValue<HomeCacheEnvelope>(key, out var envelope) && envelope is not null)
        {
            if (!envelope.HasPreEncodedBytes)
            {
                envelope = HydrateEnvelope(envelope);
                Set(device, envelope, DefaultL1Ttl);
            }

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
            if (!l1Envelope.HasPreEncodedBytes)
            {
                l1Envelope = HydrateEnvelope(l1Envelope);
                Set(normalizedDevice, l1Envelope, DefaultL1Ttl);
            }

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
                if (!l1AfterWait.HasPreEncodedBytes)
                {
                    l1AfterWait = HydrateEnvelope(l1AfterWait);
                    Set(normalizedDevice, l1AfterWait, DefaultL1Ttl);
                }

                if (IsStale(l1AfterWait))
                {
                    TriggerBackgroundRefresh(normalizedDevice);
                }

                return l1AfterWait;
            }

            var startGen = Interlocked.Read(ref _generation);

            // Check L2 Redis with a tight bounded timeout before falling back to SQL
            if (_redisCache != null)
            {
                var l2Envelope = await TryReadFromRedisBoundedAsync<HomeCacheEnvelope>(key);
                if (l2Envelope?.Payload is not null && !string.IsNullOrWhiteSpace(l2Envelope.ETag))
                {
                    var hydrated = HydrateEnvelope(l2Envelope);
                    if (Interlocked.Read(ref _generation) == startGen)
                    {
                        Set(normalizedDevice, hydrated, DefaultL1Ttl);
                        if (IsStale(hydrated))
                        {
                            TriggerBackgroundRefresh(normalizedDevice);
                        }
                    }

                    return hydrated;
                }
            }

            // Never propagate caller HttpContext.RequestAborted into the shared cache build factory;
            // bound the build to SharedBuildTimeout linked only to ApplicationStopping / disposal.
            using var buildCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            buildCts.CancelAfter(SharedBuildTimeout);

            var payload = await factory(buildCts.Token);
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

    public async Task<(HomeCacheEnvelope Desktop, HomeCacheEnvelope Mobile)> RefreshSnapshotsAsync(
        CancellationToken cancellationToken = default)
    {
        if (_scopeFactory == null)
        {
            throw new InvalidOperationException("IServiceScopeFactory is required to refresh home cache snapshots.");
        }

        var desktopLock = _deviceLocks.GetOrAdd("desktop", _ => new SemaphoreSlim(1, 1));
        var mobileLock = _deviceLocks.GetOrAdd("mobile", _ => new SemaphoreSlim(1, 1));

        await desktopLock.WaitAsync(cancellationToken);
        try
        {
            await mobileLock.WaitAsync(cancellationToken);
            try
            {
                var startGen = Interlocked.Read(ref _generation);
                var (desktopPayload, mobilePayload) = await BuildSnapshotsInScopeAsync(cancellationToken);

                var now = _timeProvider.GetUtcNow();
                var desktopEnvelope = HomeCacheEnvelope.Create(desktopPayload, now);
                var mobileEnvelope = HomeCacheEnvelope.Create(mobilePayload, now);

                if (Interlocked.Read(ref _generation) == startGen && !_disposed)
                {
                    await SetPairAtomicAsync(desktopEnvelope, mobileEnvelope);
                }

                return (desktopEnvelope, mobileEnvelope);
            }
            finally
            {
                mobileLock.Release();
            }
        }
        finally
        {
            desktopLock.Release();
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

        _appStoppingRegistration.Dispose();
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
        return HomeCacheEnvelope.Create(payload, _timeProvider.GetUtcNow());
    }

    private static HomeCacheEnvelope HydrateEnvelope(HomeCacheEnvelope envelope)
    {
        return envelope.EnsureEncoded();
    }

    private async Task<HomeIndexDto> BuildPayloadInScopeAsync(string normalizedDevice, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory!.CreateScope();
        var homeService = scope.ServiceProvider.GetRequiredService<IHomeService>();
        return await homeService.BuildHomeIndexAsync(normalizedDevice, cancellationToken);
    }

    private async Task<(HomeIndexDto Desktop, HomeIndexDto Mobile)> BuildSnapshotsInScopeAsync(
        CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory!.CreateScope();
        var homeService = scope.ServiceProvider.GetRequiredService<IHomeService>();
        var snapshots = await homeService.BuildHomeSnapshotsAsync(cancellationToken);
        if (snapshots.Desktop is not null && snapshots.Mobile is not null)
        {
            return snapshots;
        }

        var desktop = snapshots.Desktop ?? await homeService.BuildHomeIndexAsync("desktop", cancellationToken);
        var mobile = snapshots.Mobile ?? await homeService.BuildHomeIndexAsync("mobile", cancellationToken);
        return (desktop, mobile);
    }

    private async Task SetPairAtomicAsync(HomeCacheEnvelope desktopEnvelope, HomeCacheEnvelope mobileEnvelope)
    {
        Set("desktop", desktopEnvelope, DefaultL1Ttl);
        Set("mobile", mobileEnvelope, DefaultL1Ttl);

        if (_redisCache != null)
        {
            await WriteToRedisBoundedAsync(
                Task.WhenAll(
                    _redisCache.SetCachedDataAsync(DesktopCacheKey, desktopEnvelope, DefaultL2Ttl),
                    _redisCache.SetCachedDataAsync(MobileCacheKey, mobileEnvelope, DefaultL2Ttl)),
                "Redis atomic home snapshot write");
        }
    }

    private async Task<T?> TryReadFromRedisBoundedAsync<T>(string key)
    {
        if (_redisCache == null)
        {
            return default;
        }

        try
        {
            var readTask = _redisCache.GetCachedDataAsync<T>(key);
            if (readTask.IsCompleted)
            {
                return await readTask;
            }

            var completed = await Task.WhenAny(readTask, Task.Delay(RedisOpTimeout));
            if (completed == readTask)
            {
                return await readTask;
            }

            _ = ObserveBackgroundTaskAsync(readTask, $"Redis read for '{key}'");
            _logger.LogWarning(
                "Timed out waiting {TimeoutMs}ms for Redis read on key '{Key}'; falling back to SQL.",
                RedisOpTimeout.TotalMilliseconds,
                key);
            return default;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis read failed for key '{Key}'; falling back to SQL.", key);
            return default;
        }
    }

    private async Task WriteToRedisBoundedAsync(Task redisTask, string operationName)
    {
        try
        {
            if (redisTask.IsCompleted)
            {
                await redisTask;
                return;
            }

            var completed = await Task.WhenAny(redisTask, Task.Delay(RedisOpTimeout));
            if (completed == redisTask)
            {
                await redisTask;
                return;
            }

            _ = ObserveBackgroundTaskAsync(redisTask, operationName);
            _logger.LogWarning(
                "Timed out waiting {TimeoutMs}ms for {OperationName}; continuing with L1 cache.",
                RedisOpTimeout.TotalMilliseconds,
                operationName);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{OperationName} failed; continuing with L1 cache.", operationName);
        }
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

                await PreWarmSnapshotsSafeAsync(token);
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

    private async Task PreWarmSnapshotsSafeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(BackgroundRefreshTimeout);

            var desktopLock = _deviceLocks.GetOrAdd("desktop", _ => new SemaphoreSlim(1, 1));
            var mobileLock = _deviceLocks.GetOrAdd("mobile", _ => new SemaphoreSlim(1, 1));

            await desktopLock.WaitAsync(timeoutCts.Token);
            try
            {
                await mobileLock.WaitAsync(timeoutCts.Token);
                try
                {
                    if (_disposed || timeoutCts.Token.IsCancellationRequested)
                    {
                        return;
                    }

                    // Skip DB work if both desktop and mobile are already populated and fresh in L1
                    if (_memoryCache.TryGetValue<HomeCacheEnvelope>(DesktopCacheKey, out var d) &&
                        d?.Payload is not null &&
                        !string.IsNullOrWhiteSpace(d.ETag) &&
                        !IsStale(d) &&
                        _memoryCache.TryGetValue<HomeCacheEnvelope>(MobileCacheKey, out var m) &&
                        m?.Payload is not null &&
                        !string.IsNullOrWhiteSpace(m.ETag) &&
                        !IsStale(m))
                    {
                        return;
                    }

                    var startGen = Interlocked.Read(ref _generation);
                    var (desktopPayload, mobilePayload) = await BuildSnapshotsInScopeAsync(timeoutCts.Token);

                    var now = _timeProvider.GetUtcNow();
                    var desktopEnvelope = HomeCacheEnvelope.Create(desktopPayload, now);
                    var mobileEnvelope = HomeCacheEnvelope.Create(mobilePayload, now);

                    if (!_disposed && Interlocked.Read(ref _generation) == startGen)
                    {
                        await SetPairAtomicAsync(desktopEnvelope, mobileEnvelope);
                    }
                }
                finally
                {
                    mobileLock.Release();
                }
            }
            finally
            {
                desktopLock.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _disposed)
        {
            // Ignore cancellation
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Debounced pre-warm failed for home cache snapshots.");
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
