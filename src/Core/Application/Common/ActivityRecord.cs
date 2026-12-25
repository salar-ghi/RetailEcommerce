namespace Application.Common;

public enum ActivityEventPriority
{
    Low = 0,
    Normal = 1,
    Critical = 2
}

/// <summary>
/// Server-captured HTTP metadata passed from ActivityController into the
/// non-blocking ingestion service. Never trusts client-supplied UserId unless
/// backed by a validated JWT claim.
/// </summary>
public sealed record ActivityRequestContext(
    string? AuthenticatedUserId,
    string? RemoteIpAddress,
    string? UserAgent,
    DateTime ReceivedAtUtc);

/// <summary>
/// Enriched, validated activity event carried through the in-memory bounded
/// Channel&lt;ActivityRecord&gt; to ActivityIngestionWorker for bulk persistence.
/// </summary>
public sealed record ActivityRecord(
    string EventId,
    string EventType,
    string Platform,
    string? UserId,
    string? AnonymousId,
    string? SessionId,
    string? EntityType,
    string? EntityId,
    string? DeviceType,
    decimal? Value,
    int? Quantity,
    string? Path,
    string? UtmSource,
    string? UtmMedium,
    string? UtmCampaign,
    string? UtmContent,
    string? UtmTerm,
    string? Viewport,
    string? Referrer,
    string? IpHash,
    string? UserAgentFamily,
    DateTime OccurredAtUtc,
    DateTime ReceivedAtUtc,
    string? MetadataJson,
    ActivityEventPriority Priority,
    bool IsIdentityStitch,
    string? IpAddress = null,
    string? IpMasked = null,
    string? Language = null,
    string? LandingPath = null,
    string? Timezone = null);
