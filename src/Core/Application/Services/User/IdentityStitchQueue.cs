using System.Threading.Channels;
using Application.Interfaces;

namespace Application.Services;

public sealed class IdentityStitchQueue : IIdentityStitchQueue
{
    public const int DefaultCapacity = 10_000;

    private readonly Channel<IdentityStitchJob> _channel;
    private long _enqueuedTotal;
    private long _processedTotal;

    public IdentityStitchQueue(int capacity = DefaultCapacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity), "Queue capacity must be positive.");

        Capacity = capacity;
        _channel = Channel.CreateBounded<IdentityStitchJob>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    }

    public int Capacity { get; }
    public long EnqueuedTotal => Interlocked.Read(ref _enqueuedTotal);
    public long ProcessedTotal => Interlocked.Read(ref _processedTotal);
    public ChannelReader<IdentityStitchJob> Reader => _channel.Reader;

    public bool TryEnqueue(IdentityStitchJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (string.IsNullOrWhiteSpace(job.AnonymousId) || string.IsNullOrWhiteSpace(job.UserId))
            return false;

        var normalized = job with
        {
            AnonymousId = job.AnonymousId.Trim(),
            UserId = job.UserId.Trim(),
            LinkedAtUtc = job.LinkedAtUtc.Kind == DateTimeKind.Utc
                ? job.LinkedAtUtc
                : job.LinkedAtUtc.ToUniversalTime()
        };

        if (_channel.Writer.TryWrite(normalized))
        {
            Interlocked.Increment(ref _enqueuedTotal);
            return true;
        }

        return false;
    }

    public void RecordProcessed()
    {
        Interlocked.Increment(ref _processedTotal);
    }
}
