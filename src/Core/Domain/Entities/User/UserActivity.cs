namespace Domain.Entities;

public class UserActivity : BaseModel<long>
{
    public string EventId { get; set; } = Guid.NewGuid().ToString("D");
    public string EventType { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string? AnonymousId { get; set; }
    public string? SessionId { get; set; }
    public string Platform { get; set; } = "bazaar-azad";
    public string Action { get; set; } = string.Empty;
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? DeviceType { get; set; }
    public decimal? Value { get; set; }
    public int? Quantity { get; set; }
    public string? Path { get; set; }
    public string? Method { get; set; }
    public int? StatusCode { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmContent { get; set; }
    public string? UtmTerm { get; set; }
    public string? Viewport { get; set; }
    public string? Referrer { get; set; }
    public string? IpAddress { get; set; }
    public string? IpMasked { get; set; }
    public string? IpHash { get; set; }
    public string? UserAgent { get; set; }
    public string? UserAgentFamily { get; set; }
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime ReceivedAtUtc { get; set; } = DateTime.UtcNow;
    public string? MetadataJson { get; set; }
}
