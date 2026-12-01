using System.Threading.Channels;
using Application.Common;

namespace Application.Interfaces;

public interface IActivityIngestionQueue
{
    int Capacity { get; }
    int ApproximateCount { get; }
    long EnqueuedTotal { get; }
    long DroppedTotal { get; }
    long ShedLowPriorityTotal { get; }
    long FlushedTotal { get; }
    ChannelReader<ActivityRecord> Reader { get; }

    bool TryEnqueue(ActivityRecord record);
    void RecordFlushed(int count);
}

public interface IActivityBatchWriter
{
    Task<int> WriteBatchAsync(IReadOnlyList<ActivityRecord> records, CancellationToken cancellationToken = default);
}

public interface IActivityRollupService
{
    Task<ActivityRollupRunResultDto> AggregateDateAsync(DateTime utcDate, CancellationToken cancellationToken = default);
    Task<int> PurgeExpiredRawEventsAsync(int retentionDays = 90, int batchSize = 5000, CancellationToken cancellationToken = default);
}
