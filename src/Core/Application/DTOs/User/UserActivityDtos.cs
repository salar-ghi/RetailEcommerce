using System.Text.Json;

namespace Application.DTOs;

public class ActivitySessionContextDto
{
    public string? DeviceType { get; set; }
    public string? Viewport { get; set; }
    public string? Language { get; set; }
    public string? Referrer { get; set; }
    public string? LandingPath { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmContent { get; set; }
    public string? UtmTerm { get; set; }
}

public class ActivityEventDto
{
    public string? EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public DateTime? OccurredAt { get; set; }
    public string? Path { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public decimal? Value { get; set; }
    public int? Quantity { get; set; }
    public Dictionary<string, JsonElement>? Metadata { get; set; }
}

/// <summary>
/// Batch payload sent by bazaar-azad/src/lib/activity/transport.ts to POST /api/Activity/batch.
/// Also accepts legacy <see cref="Activities"/> payloads for backward compatibility.
/// </summary>
public class ActivityBatchRequest
{
    public string? SessionId { get; set; }
    public string? AnonymousId { get; set; }
    public string? UserId { get; set; }
    public string? Platform { get; set; }
    public DateTime? SentAt { get; set; }
    public ActivitySessionContextDto? Context { get; set; }
    public List<ActivityEventDto>? Events { get; set; }
    public List<TrackUserActivityDto>? Activities { get; set; }
}

public class ActivityBatchAcceptedResponse
{
    public int Accepted { get; set; }
    public int Rejected { get; set; }
    public int Dropped { get; set; }
    public DateTime QueuedAtUtc { get; set; }
}

public class ActivityIngestionStatsDto
{
    public int Capacity { get; set; }
    public int ApproximateQueueDepth { get; set; }
    public double FillRatio { get; set; }
    public long EnqueuedTotal { get; set; }
    public long DroppedTotal { get; set; }
    public long ShedLowPriorityTotal { get; set; }
    public long FlushedTotal { get; set; }
}

public class DailyProductMetricDto
{
    public DateTime MetricDateUtc { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public int QuickViews { get; set; }
    public int Views { get; set; }
    public int AddToCartCount { get; set; }
    public int RemoveFromCartCount { get; set; }
    public int WishlistToggles { get; set; }
    public int PurchaseCount { get; set; }
    public int PurchaseQuantity { get; set; }
    public decimal PurchaseRevenue { get; set; }
    public int UniqueSessions { get; set; }
}

public class DailyCampaignMetricDto
{
    public DateTime MetricDateUtc { get; set; }
    public string UtmSource { get; set; } = string.Empty;
    public string UtmMedium { get; set; } = string.Empty;
    public string UtmCampaign { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public int Sessions { get; set; }
    public int PageViews { get; set; }
    public int AddToCartCount { get; set; }
    public int CheckoutSteps { get; set; }
    public int PurchaseCount { get; set; }
    public decimal PurchaseRevenue { get; set; }
}

public class DailySearchTermDto
{
    public DateTime MetricDateUtc { get; set; }
    public string SearchTerm { get; set; } = string.Empty;
    public int SearchCount { get; set; }
    public int ZeroResultCount { get; set; }
    public int ClickThroughCount { get; set; }
    public int UniqueSessions { get; set; }
}

public class ActivityRollupRunResultDto
{
    public DateTime MetricDateUtc { get; set; }
    public int ProductMetricsUpserted { get; set; }
    public int CampaignMetricsUpserted { get; set; }
    public int SearchTermsUpserted { get; set; }
    public DateTime CompletedAtUtc { get; set; }
}

public class TrackUserActivityDto
{
    public string? EventId { get; set; }
    public string? UserId { get; set; }
    public string? AnonymousId { get; set; }
    public string? SessionId { get; set; }
    public string Platform { get; set; } = "bazaar-azad"; // bazaar-azad or store-panel
    public string Action { get; set; } = string.Empty; // page_view, product_view, search, add_to_cart, remove_from_cart, checkout_step, admin_edit, filter_category, etc.
    public string? EntityType { get; set; } // Product, Category, Order, etc.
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
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public DateTime? OccurredAt { get; set; }
    public string? MetadataJson { get; set; }
}

public class BatchTrackUserActivityDto
{
    public List<TrackUserActivityDto> Activities { get; set; } = new();
}

public class UserActivityDto
{
    public long Id { get; set; }
    public string EventId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string? UserId { get; set; }
    public string? AnonymousId { get; set; }
    public string? SessionId { get; set; }
    public string Platform { get; set; } = string.Empty;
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
    public string? UtmCampaign { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public string? UserAgentFamily { get; set; }
    public string? MetadataJson { get; set; }
    public DateTime OccurredAtUtc { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    public DateTime CreatedTime { get; set; }
}

public class UserActivityFilterDto
{
    public string? Platform { get; set; }
    public string? UserId { get; set; }
    public string? AnonymousId { get; set; }
    public string? SessionId { get; set; }
    public string? Action { get; set; }
    public string? EventType { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    public string? DeviceType { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmCampaign { get; set; }
    public bool IncludeStitchedAnonymous { get; set; } = true;
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

public class PagedResultDto<T>
{
    public IReadOnlyList<T> Items { get; set; } = Array.Empty<T>();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages => PageSize > 0 ? (int)Math.Ceiling((double)TotalCount / PageSize) : 0;
}

public class UserActivitySummaryDto
{
    public int TotalEvents { get; set; }
    public int UniqueUsers { get; set; }
    public int UniqueSessions { get; set; }
    public IReadOnlyDictionary<string, int> ActionBreakdown { get; set; } = new Dictionary<string, int>();
    public IReadOnlyDictionary<string, int> PlatformBreakdown { get; set; } = new Dictionary<string, int>();
    public IReadOnlyList<TopTrackedEntityDto> TopViewedProducts { get; set; } = Array.Empty<TopTrackedEntityDto>();
    public IReadOnlyList<TopTrackedEntityDto> TopSearchedKeywords { get; set; } = Array.Empty<TopTrackedEntityDto>();
}

public class TopTrackedEntityDto
{
    public string EntityId { get; set; } = string.Empty;
    public string? Name { get; set; }
    public int Count { get; set; }
}
