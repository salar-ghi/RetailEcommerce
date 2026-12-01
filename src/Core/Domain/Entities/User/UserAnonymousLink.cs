namespace Domain.Entities;

/// <summary>
/// Lightweight lookup mapping anonymous visitor IDs to authenticated UserIds.
/// Avoids locking/updating millions of historical UserActivities rows on login;
/// analytics queries join this table at read time.
/// </summary>
public class UserAnonymousLink
{
    public long Id { get; set; }
    public string AnonymousId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public DateTime FirstSeenAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAtUtc { get; set; } = DateTime.UtcNow;
}
