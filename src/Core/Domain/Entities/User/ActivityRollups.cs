namespace Domain.Entities;

public class DailyFunnelMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string DeviceType { get; set; } = "unknown";
    public string UtmSource { get; set; } = "(direct)";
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
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyProductMetric
{
    public long Id { get; set; }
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
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailySearchMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string SearchTerm { get; set; } = string.Empty;
    public int SearchCount { get; set; }
    public int ZeroResultCount { get; set; }
    public int ClickThroughCount { get; set; }
    public int UniqueSessions { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyBannerMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string BannerId { get; set; } = string.Empty;
    public string? BannerName { get; set; }
    public string Placement { get; set; } = "unknown";
    public string DeviceType { get; set; } = "unknown";
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public int AttributedOrders { get; set; }
    public decimal AttributedRevenue { get; set; }
    public int UniqueSessions { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyWebVital
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string MetricName { get; set; } = string.Empty; // LCP, INP, CLS, FCP, TTFB
    public string RouteGroup { get; set; } = "other";
    public string DeviceType { get; set; } = "unknown";
    public int SampleCount { get; set; }
    public double AvgValue { get; set; }
    public double P50Value { get; set; }
    public double P75Value { get; set; }
    public double P95Value { get; set; }
    public int GoodCount { get; set; }
    public int NeedsImprovementCount { get; set; }
    public int PoorCount { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyCampaignMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string UtmSource { get; set; } = string.Empty;
    public string UtmMedium { get; set; } = string.Empty;
    public string UtmCampaign { get; set; } = string.Empty;
    public string DeviceType { get; set; } = "unknown";
    public int Sessions { get; set; }
    public int PageViews { get; set; }
    public int AddToCartCount { get; set; }
    public int CheckoutSteps { get; set; }
    public int PurchaseCount { get; set; }
    public decimal PurchaseRevenue { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyUserMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string VisitorKey { get; set; } = string.Empty; // Resolved UserId, or "anon:{AnonymousId}", or "sess:{SessionId}"
    public string? UserId { get; set; }
    public string? AnonymousId { get; set; }
    public bool IsAnonymous { get; set; }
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
    public string PrimaryDevice { get; set; } = "unknown";
    public string? LastUtmSource { get; set; }
    public string? LastUtmCampaign { get; set; }
    public DateTime LastActiveAtUtc { get; set; }
    public double LcpSumMs { get; set; }
    public int LcpSampleCount { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyCheckoutStepMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public int Step { get; set; }
    public string StepName { get; set; } = string.Empty;
    public string DeviceType { get; set; } = "unknown";
    public int DistinctSessions { get; set; }
    public int EventCount { get; set; }
    public decimal TotalValue { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyCheckoutFrictionMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public int Step { get; set; }
    public string StepLabel { get; set; } = string.Empty;
    public string InvalidField { get; set; } = "unknown";
    public string DeviceType { get; set; } = "unknown";
    public int ErrorCount { get; set; }
    public int AffectedSessions { get; set; }
    public string? TopReason { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyFilterGapMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string CategorySlug { get; set; } = string.Empty;
    public string Brands { get; set; } = string.Empty;
    public string AttrKeys { get; set; } = string.Empty;
    public string FilterSignature { get; set; } = string.Empty;
    public int FilterCount { get; set; }
    public int ZeroResultCount { get; set; }
    public int UniqueSessions { get; set; }
    public DateTime LastSeenAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyPricingStrategyMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string PricingStrategy { get; set; } = "unknown";
    public int Views { get; set; }
    public int AddToCartCount { get; set; }
    public int PurchaseCount { get; set; }
    public decimal PurchaseRevenue { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class DailyPromoMetric
{
    public long Id { get; set; }
    public DateTime MetricDateUtc { get; set; }
    public string Code { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public int SuccessCount { get; set; }
    public int FailCount { get; set; }
    public string? TopFailReason { get; set; }
    public decimal AttributedRevenue { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public class BehaviorGoal
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string MetricKey { get; set; } = string.Empty;
    public decimal TargetValue { get; set; }
    public string Unit { get; set; } = "%";
    public string Direction { get; set; } = "higher_better"; // higher_better | lower_better
    public string Range { get; set; } = "7d"; // 7d | 30d | 90d
    public string TeamOwner { get; set; } = "product"; // marketing | seller | product
    public string? UserId { get; set; }
    public string? Notes { get; set; }
    public string? CreatedByUserId { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}
