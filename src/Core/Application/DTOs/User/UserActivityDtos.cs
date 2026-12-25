using System.Text.Json;

namespace Application.DTOs;

public class ActivitySessionContextDto
{
    public string? DeviceType { get; set; }
    public string? Viewport { get; set; }
    public string? Language { get; set; }
    public string? Timezone { get; set; }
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

public class DailyFunnelMetricDto
{
    public DateTime MetricDateUtc { get; set; }
    public string DeviceType { get; set; } = string.Empty;
    public string UtmSource { get; set; } = string.Empty;
    public int Sessions { get; set; }
    public int PageViews { get; set; }
    public int ProductViews { get; set; }
    public int AddToCartSessions { get; set; }
    public int AddToCartEvents { get; set; }
    public int CheckoutStepSessions { get; set; }
    public int CheckoutSteps { get; set; }
    public int Step0Sessions { get; set; }
    public int Step1Sessions { get; set; }
    public int Step2Sessions { get; set; }
    public int Step3Sessions { get; set; }
    public int FrictionEvents { get; set; }
    public int PurchaseSessions { get; set; }
    public int PurchaseCount { get; set; }
    public decimal PurchaseRevenue { get; set; }
    public double CartRatePercent => Sessions > 0 ? Math.Round(100.0 * AddToCartSessions / Sessions, 2) : 0;
    public double CheckoutRatePercent => Sessions > 0 ? Math.Round(100.0 * CheckoutStepSessions / Sessions, 2) : 0;
    public double PurchaseConversionRatePercent => Sessions > 0 ? Math.Round(100.0 * PurchaseSessions / Sessions, 2) : 0;
}

public class DailyProductMetricDto
{
    public DateTime MetricDateUtc { get; set; }
    public string ProductId { get; set; } = string.Empty;
    public string? ProductName { get; set; }
    public string? CategoryName { get; set; }
    public string? CoverImage { get; set; }
    public bool InStock { get; set; } = true;
    public bool HasIntroduction { get; set; }
    public string? PricingStrategy { get; set; }
    public decimal? UnitPrice { get; set; }
    public int OosVariantSelectCount { get; set; }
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
    public double CtrPercent => Impressions > 0 ? Math.Round(100.0 * Clicks / Impressions, 2) : 0;
    public double ViewToCartRatePercent => Views > 0 ? Math.Round(100.0 * AddToCartCount / Views, 2) : 0;
}

public class IntroComparisonDto
{
    public int WithIntroViews { get; set; }
    public double WithIntroAddToCartPct { get; set; }
    public double WithIntroPurchasePct { get; set; }
    public int WithoutIntroViews { get; set; }
    public double WithoutIntroAddToCartPct { get; set; }
    public double WithoutIntroPurchasePct { get; set; }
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

public class DailySearchMetricDto
{
    public DateTime MetricDateUtc { get; set; }
    public string SearchTerm { get; set; } = string.Empty;
    public int SearchCount { get; set; }
    public int ZeroResultCount { get; set; }
    public int ClickThroughCount { get; set; }
    public int UniqueSessions { get; set; }
    public double ZeroResultRatePercent => SearchCount > 0 ? Math.Round(100.0 * ZeroResultCount / SearchCount, 2) : 0;
    public double CtrPercent => SearchCount > 0 ? Math.Round(100.0 * ClickThroughCount / SearchCount, 2) : 0;
}

public class DailyBannerMetricDto
{
    public DateTime MetricDateUtc { get; set; }
    public string BannerId { get; set; } = string.Empty;
    public string? BannerName { get; set; }
    public string Placement { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public int AttributedOrders { get; set; }
    public decimal AttributedRevenue { get; set; }
    public int UniqueSessions { get; set; }
    public double CtrPercent => Impressions > 0 ? Math.Round(100.0 * Clicks / Impressions, 2) : 0;
}

public class DailyWebVitalDto
{
    public DateTime MetricDateUtc { get; set; }
    public string MetricName { get; set; } = string.Empty;
    public string RouteGroup { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public int SampleCount { get; set; }
    public double AvgValue { get; set; }
    public double P50Value { get; set; }
    public double P75Value { get; set; }
    public double P95Value { get; set; }
    public int GoodCount { get; set; }
    public int NeedsImprovementCount { get; set; }
    public int PoorCount { get; set; }
    public double GoodRatePercent => SampleCount > 0 ? Math.Round(100.0 * GoodCount / SampleCount, 2) : 0;
}

public class DailyCheckoutStepMetricDto
{
    public int Step { get; set; }
    public string StepName { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public int DistinctSessions { get; set; }
    public int MobileSessions { get; set; }
    public int DesktopSessions { get; set; }
    public int EventCount { get; set; }
    public decimal TotalValue { get; set; }
}

public class DailyCheckoutFrictionMetricDto
{
    public int Step { get; set; }
    public string StepLabel { get; set; } = string.Empty;
    public string InvalidField { get; set; } = string.Empty;
    public string DeviceType { get; set; } = string.Empty;
    public int ErrorCount { get; set; }
    public int AffectedSessions { get; set; }
    public string? TopReason { get; set; }
}

public class CheckoutFrictionReportDto
{
    public DateTime FromDateUtc { get; set; }
    public DateTime ToDateUtc { get; set; }
    public IReadOnlyList<DailyCheckoutStepMetricDto> Steps { get; set; } = Array.Empty<DailyCheckoutStepMetricDto>();
    public IReadOnlyList<DailyCheckoutFrictionMetricDto> Friction { get; set; } = Array.Empty<DailyCheckoutFrictionMetricDto>();
}

public class DailyFilterGapMetricDto
{
    public DateTime MetricDateUtc { get; set; }
    public string CategorySlug { get; set; } = string.Empty;
    public string Brands { get; set; } = string.Empty;
    public string AttrKeys { get; set; } = string.Empty;
    public string FilterSignature { get; set; } = string.Empty;
    public int FilterCount { get; set; }
    public int ZeroResultCount { get; set; }
    public int UniqueSessions { get; set; }
    public DateTime LastSeenAt { get; set; }
}

public class PricingStrategyMetricDto
{
    public string PricingStrategy { get; set; } = string.Empty;
    public int Views { get; set; }
    public int AddToCarts { get; set; }
    public double AddToCartRatePct { get; set; }
    public int Purchases { get; set; }
    public double ConversionPct { get; set; }
    public decimal Revenue { get; set; }
}

public class DailyPromoMetricDto
{
    public string Code { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public int SuccessCount { get; set; }
    public int FailCount { get; set; }
    public double SuccessRatePct { get; set; }
    public string? TopFailReason { get; set; }
    public decimal AttributedRevenue { get; set; }
}

public class PricingPromoAnalyticsDto
{
    public DateTime FromDateUtc { get; set; }
    public DateTime ToDateUtc { get; set; }
    public IReadOnlyList<PricingStrategyMetricDto> Strategies { get; set; } = Array.Empty<PricingStrategyMetricDto>();
    public IReadOnlyList<DailyPromoMetricDto> Promos { get; set; } = Array.Empty<DailyPromoMetricDto>();
    public int PromosTotalCount { get; set; }
    public double OverallPromoSuccessPct { get; set; }
}

public class UserBehaviorSummaryDto
{
    public string UserId { get; set; } = string.Empty;
    public string? AnonymousId { get; set; }
    public bool IsAnonymous { get; set; }
    public string? FullName { get; set; }
    public string? Username { get; set; }
    public string? PhoneNumber { get; set; }
    public int SessionCount { get; set; }
    public int TotalEvents { get; set; }
    public int ProductImpressions { get; set; }
    public int ProductViews { get; set; }
    public int AddToCartCount { get; set; }
    public int CheckoutStartCount { get; set; }
    public int PurchaseCount { get; set; }
    public decimal TotalRevenue { get; set; }
    public int ZeroResultSearches { get; set; }
    public int CheckoutFrictionCount { get; set; }
    public int PromoAttempts { get; set; }
    public double ConversionRatePct { get; set; }
    public string PrimaryDevice { get; set; } = "unknown";
    public string? LastUtmSource { get; set; }
    public string? LastUtmCampaign { get; set; }
    public DateTime? LastActiveAt { get; set; }
    public double? AvgLcpMs { get; set; }
    public string? LastIpAddress { get; set; }
    public string? LastIpMasked { get; set; }
    public string? UserAgentFamily { get; set; }
    public string? Viewport { get; set; }
    public string? FirstReferrer { get; set; }
    public string? FirstLandingPath { get; set; }
    public string? LastPath { get; set; }
    public DateTime? FirstSeenAt { get; set; }
    public bool IsStitchedFromAnonymous { get; set; }
}

public class BehaviorGoalDto
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string MetricKey { get; set; } = string.Empty;
    public decimal TargetValue { get; set; }
    public string Unit { get; set; } = "%";
    public string Direction { get; set; } = "higher_better";
    public string Range { get; set; } = "7d";
    public string TeamOwner { get; set; } = "product";
    public string? UserId { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CreateBehaviorGoalRequest
{
    public string Title { get; set; } = string.Empty;
    public string MetricKey { get; set; } = string.Empty;
    public decimal TargetValue { get; set; }
    public string Unit { get; set; } = "%";
    public string Direction { get; set; } = "higher_better";
    public string Range { get; set; } = "7d";
    public string TeamOwner { get; set; } = "product";
    public string? UserId { get; set; }
    public string? Notes { get; set; }
}

public class ActivityAnalyticsDashboardDto
{
    public DateTime FromDateUtc { get; set; }
    public DateTime ToDateUtc { get; set; }
    public DateTime GeneratedAtUtc { get; set; }
    public IReadOnlyList<DailyFunnelMetricDto> Funnel { get; set; } = Array.Empty<DailyFunnelMetricDto>();
    public IReadOnlyList<DailyProductMetricDto> TopProducts { get; set; } = Array.Empty<DailyProductMetricDto>();
    public IntroComparisonDto IntroComparison { get; set; } = new();
    public IReadOnlyList<DailySearchMetricDto> TopSearches { get; set; } = Array.Empty<DailySearchMetricDto>();
    public IReadOnlyList<DailySearchMetricDto> ZeroResultSearches { get; set; } = Array.Empty<DailySearchMetricDto>();
    public IReadOnlyList<DailyBannerMetricDto> Banners { get; set; } = Array.Empty<DailyBannerMetricDto>();
    public IReadOnlyList<DailyWebVitalDto> WebVitals { get; set; } = Array.Empty<DailyWebVitalDto>();
    public IReadOnlyList<DailyCampaignMetricDto> Campaigns { get; set; } = Array.Empty<DailyCampaignMetricDto>();
    public IReadOnlyList<DailyCheckoutStepMetricDto> CheckoutSteps { get; set; } = Array.Empty<DailyCheckoutStepMetricDto>();
    public IReadOnlyList<DailyCheckoutFrictionMetricDto> CheckoutFriction { get; set; } = Array.Empty<DailyCheckoutFrictionMetricDto>();
    public IReadOnlyList<DailyFilterGapMetricDto> FilterGaps { get; set; } = Array.Empty<DailyFilterGapMetricDto>();
}

public class ActivityRollupRunResultDto
{
    public DateTime MetricDateUtc { get; set; }
    public int FunnelMetricsUpserted { get; set; }
    public int ProductMetricsUpserted { get; set; }
    public int SearchMetricsUpserted { get; set; }
    public int BannerMetricsUpserted { get; set; }
    public int WebVitalsUpserted { get; set; }
    public int CampaignMetricsUpserted { get; set; }
    public int UserMetricsUpserted { get; set; }
    public int CheckoutStepMetricsUpserted { get; set; }
    public int CheckoutFrictionMetricsUpserted { get; set; }
    public int FilterGapMetricsUpserted { get; set; }
    public int PricingStrategyMetricsUpserted { get; set; }
    public int PromoMetricsUpserted { get; set; }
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
    public string? Viewport { get; set; }
    public string? Referrer { get; set; }
    public string? Language { get; set; }
    public string? LandingPath { get; set; }
    public string? Timezone { get; set; }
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
    public string? IpMasked { get; set; }
    public string? LastIpAddress { get; set; }
    public string? LastIpMasked { get; set; }
    public string? Viewport { get; set; }
    public string? FirstReferrer { get; set; }
    public string? FirstLandingPath { get; set; }
    public string? LastPath { get; set; }
    public DateTime? FirstSeenAt { get; set; }
    public bool IsStitchedFromAnonymous { get; set; }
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
    public int PageIndex => Page;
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
