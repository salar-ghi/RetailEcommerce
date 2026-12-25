namespace Domain.Entities;

/// <summary>
/// Compact visitor profile keyed by AnonymousId storing latest device/network context,
/// first-touch acquisition metadata, and optional linked authenticated UserId.
/// Upserted via set-based SQL MERGE per flushed activity batch.
/// </summary>
public class VisitorProfile
{
    public long Id { get; set; }
    public string AnonymousId { get; set; } = string.Empty;
    public string? LinkedUserId { get; set; }
    public DateTime FirstSeenAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAtUtc { get; set; } = DateTime.UtcNow;
    public string? LastIpAddress { get; set; }
    public string? LastIpMasked { get; set; }
    public string? LastDeviceType { get; set; }
    public string? LastUserAgentFamily { get; set; }
    public string? LastViewport { get; set; }
    public string? LastLanguage { get; set; }
    public string? LastTimezone { get; set; }
    public string? FirstReferrer { get; set; }
    public string? FirstLandingPath { get; set; }
    public string? LastPath { get; set; }
    public string? FirstUtmSource { get; set; }
    public string? FirstUtmMedium { get; set; }
    public string? FirstUtmCampaign { get; set; }
    public string? LastUtmSource { get; set; }
    public string? LastUtmCampaign { get; set; }
    public int TotalSessions { get; set; }
    public int TotalEvents { get; set; }
}
