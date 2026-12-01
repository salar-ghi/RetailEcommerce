using System.Threading.Channels;
using Application.Common;
using Application.Interfaces;

namespace Application.Services;

/// <summary>
/// Singleton bounded in-memory ingestion buffer for non-blocking activity tracking.
/// Protects RAM under traffic spikes via BoundedChannelFullMode.DropOldest and
/// proactively sheds low-priority impression events when fill exceeds 80% so
/// critical conversion events (purchase, add_to_cart, checkout_step, user_identify)
/// are always preserved.
/// </summary>
public sealed class ActivityIngestionQueue : IActivityIngestionQueue
{
    public const int DefaultCapacity = 50_000;
    public const double LowPriorityShedThreshold = 0.80;

    private readonly Channel<ActivityRecord> _channel;
    private readonly int _lowPriorityShedCount;
    private long _enqueuedTotal;
    private long _droppedTotal;
    private long _shedLowPriorityTotal;
    private long _flushedTotal;

    public ActivityIngestionQueue(int capacity = DefaultCapacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Queue capacity must be positive.");

        Capacity = capacity;
        _lowPriorityShedCount = Math.Max(1, (int)Math.Floor(capacity * LowPriorityShedThreshold));

        _channel = Channel.CreateBounded<ActivityRecord>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    }

    public int Capacity { get; }
    public int ApproximateCount => _channel.Reader.Count;
    public long EnqueuedTotal => Interlocked.Read(ref _enqueuedTotal);
    public long DroppedTotal => Interlocked.Read(ref _droppedTotal);
    public long ShedLowPriorityTotal => Interlocked.Read(ref _shedLowPriorityTotal);
    public long FlushedTotal => Interlocked.Read(ref _flushedTotal);
    public ChannelReader<ActivityRecord> Reader => _channel.Reader;

    public bool TryEnqueue(ActivityRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        // When queue fill >= 80%, shed low-priority impressions (product_impression / banner_impression)
        // first so critical events (purchase, add_to_cart, checkout_step, user_identify) keep headroom.
        if (record.Priority == ActivityEventPriority.Low &&
            _channel.Reader.Count >= _lowPriorityShedCount)
        {
            Interlocked.Increment(ref _droppedTotal);
            Interlocked.Increment(ref _shedLowPriorityTotal);
            return false;
        }

        if (_channel.Writer.TryWrite(record))
        {
            Interlocked.Increment(ref _enqueuedTotal);
            return true;
        }

        Interlocked.Increment(ref _droppedTotal);
        return false;
    }

    public void RecordFlushed(int count)
    {
        if (count > 0)
            Interlocked.Add(ref _flushedTotal, count);
    }
}
