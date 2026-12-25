using System.Threading.Channels;

namespace Application.Interfaces;

public sealed record IdentityStitchJob(
    string AnonymousId,
    string UserId,
    DateTime LinkedAtUtc);

/// <summary>
/// Non-blocking in-memory queue for retroactive identity stitching (AnonymousId -> UserId).
/// Ensures login/signup/register and activity batch ingestion never block on backfill SQL.
/// </summary>
public interface IIdentityStitchQueue
{
    int Capacity { get; }
    long EnqueuedTotal { get; }
    long ProcessedTotal { get; }
    ChannelReader<IdentityStitchJob> Reader { get; }

    bool TryEnqueue(IdentityStitchJob job);
    void RecordProcessed();
}

public interface IIdentityStitchProcessor
{
    Task ProcessJobAsync(IdentityStitchJob job, CancellationToken cancellationToken = default);
}
