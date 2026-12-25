using Application.Common;
using Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

/// <summary>
/// Single-reader BackgroundService that drains the bounded ActivityIngestionQueue
/// in chunks of 200-500 rows OR every 1-2 seconds (whichever occurs first) and
/// persists each chunk in a single bulk database call.
/// </summary>
public sealed class ActivityIngestionWorker : BackgroundService
{
    public const int DefaultBatchSize = 300;
    public const int DefaultFlushIntervalMs = 5000;

    private readonly IActivityIngestionQueue _queue;
    private readonly IActivityBatchWriter _batchWriter;
    private readonly ILogger<ActivityIngestionWorker> _logger;
    private readonly int _batchSize;
    private readonly TimeSpan _flushInterval;

    public ActivityIngestionWorker(
        IActivityIngestionQueue queue,
        IActivityBatchWriter batchWriter,
        ILogger<ActivityIngestionWorker> logger,
        IConfiguration? configuration = null)
    {
        _queue = queue;
        _batchWriter = batchWriter;
        _logger = logger;

        var configuredBatchSize = configuration?.GetValue<int?>("ActivityTracking:BatchSize") ?? DefaultBatchSize;
        var configuredFlushMs = configuration?.GetValue<int?>("ActivityTracking:FlushIntervalMs") ?? DefaultFlushIntervalMs;

        _batchSize = Math.Clamp(configuredBatchSize, 1, 500);
        _flushInterval = TimeSpan.FromMilliseconds(Math.Clamp(configuredFlushMs, 100, 10_000));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var buffer = new List<ActivityRecord>(_batchSize);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!await _queue.Reader.WaitToReadAsync(stoppingToken))
                    break;

                await CollectChunkAsync(buffer, stoppingToken);

                if (buffer.Count > 0)
                {
                    await FlushChunkSafeAsync(buffer, stoppingToken);
                    buffer.Clear();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal graceful shutdown
        }

        // Best-effort final drain on graceful shutdown so critical events (e.g. purchase) are preserved.
        await DrainRemainingOnShutdownAsync(buffer);
    }

    internal async Task<int> DrainOnceAsync(CancellationToken cancellationToken = default)
    {
        var buffer = new List<ActivityRecord>(_batchSize);
        while (buffer.Count < _batchSize && _queue.Reader.TryRead(out var item))
        {
            buffer.Add(item);
        }

        if (buffer.Count == 0)
            return 0;

        var written = await _batchWriter.WriteBatchAsync(buffer, cancellationToken);
        _queue.RecordFlushed(written);
        return written;
    }

    private async Task CollectChunkAsync(List<ActivityRecord> buffer, CancellationToken stoppingToken)
    {
        var deadline = DateTime.UtcNow + _flushInterval;

        while (buffer.Count < _batchSize)
        {
            while (buffer.Count < _batchSize && _queue.Reader.TryRead(out var record))
            {
                buffer.Add(record);
            }

            if (buffer.Count >= _batchSize)
                break;

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
                break;

            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            delayCts.CancelAfter(remaining);

            try
            {
                if (!await _queue.Reader.WaitToReadAsync(delayCts.Token))
                    break;
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // Flush window elapsed — flush whatever we collected so far
                break;
            }
        }
    }

    private async Task FlushChunkSafeAsync(List<ActivityRecord> buffer, CancellationToken cancellationToken)
    {
        try
        {
            var written = await _batchWriter.WriteBatchAsync(buffer, cancellationToken);
            _queue.RecordFlushed(written);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ActivityIngestionWorker failed to flush batch of {Count} activity events.", buffer.Count);
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }
    }

    private async Task DrainRemainingOnShutdownAsync(List<ActivityRecord> buffer)
    {
        using var shutdownCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            if (buffer.Count > 0)
            {
                var written = await _batchWriter.WriteBatchAsync(buffer, shutdownCts.Token);
                _queue.RecordFlushed(written);
                buffer.Clear();
            }

            while (_queue.Reader.TryRead(out var record))
            {
                buffer.Add(record);
                if (buffer.Count >= _batchSize)
                {
                    var written = await _batchWriter.WriteBatchAsync(buffer, shutdownCts.Token);
                    _queue.RecordFlushed(written);
                    buffer.Clear();
                }
            }

            if (buffer.Count > 0)
            {
                var written = await _batchWriter.WriteBatchAsync(buffer, shutdownCts.Token);
                _queue.RecordFlushed(written);
                buffer.Clear();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Shutdown drain of ActivityIngestionQueue ended early with {Remaining} unflushed event(s).", buffer.Count);
        }
    }
}
