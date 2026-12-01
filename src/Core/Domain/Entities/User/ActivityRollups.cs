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
    public string Placement { get; set; } = "unknown";
    public string DeviceType { get; set; } = "unknown";
    public int Impressions { get; set; }
    public int Clicks { get; set; }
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
