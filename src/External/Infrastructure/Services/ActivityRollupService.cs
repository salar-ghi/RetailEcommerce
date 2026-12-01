using System.Text.Json;
using Application.DTOs;
using Application.Interfaces;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

/// <summary>
/// Scheduled CQRS rollup service that aggregates raw UserActivities for a UTC day into compact
/// summary tables (DailyFunnelMetrics, DailyProductMetrics, DailySearchMetrics, DailyBannerMetrics,
/// DailyWebVitals, DailyCampaignMetrics) and invalidates the analytics read cache.
/// </summary>
public sealed class ActivityRollupService : IActivityRollupService
{
    private static readonly HashSet<string> ProductMetricEvents = new(StringComparer.Ordinal)
    {
        "product_impression",
        "product_click",
        "product_quick_view",
        "product_view",
        "add_to_cart",
        "remove_from_cart",
        "wishlist_toggle",
        "purchase"
    };

    private readonly IDbContextFactory<ActivityDbContext> _dbContextFactory;
    private readonly ILogger<ActivityRollupService> _logger;
    private readonly IActivityAnalyticsCache? _analyticsCache;

    public ActivityRollupService(
        IDbContextFactory<ActivityDbContext> dbContextFactory,
        ILogger<ActivityRollupService> logger,
        IActivityAnalyticsCache? analyticsCache = null)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _analyticsCache = analyticsCache;
    }

    public async Task<ActivityRollupRunResultDto> AggregateDateAsync(DateTime utcDate, CancellationToken cancellationToken = default)
    {
        var dayStart = DateTime.SpecifyKind(utcDate.Date, DateTimeKind.Utc);
        var dayEnd = dayStart.AddDays(1);
        var now = DateTime.UtcNow;

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var dayEvents = await db.UserActivities
            .AsNoTracking()
            .Where(a => !a.IsDeleted && a.OccurredAtUtc >= dayStart && a.OccurredAtUtc < dayEnd)
            .Select(a => new
            {
                EventType = string.IsNullOrEmpty(a.EventType) ? a.Action : a.EventType,
                a.EntityType,
                a.EntityId,
                a.SessionId,
                a.DeviceType,
                a.Value,
                a.Quantity,
                a.Path,
                a.UtmSource,
                a.UtmMedium,
                a.UtmCampaign,
                a.MetadataJson
            })
            .ToListAsync(cancellationToken);

        // 1. DailyFunnelMetrics
        var funnelMetrics = dayEvents
            .GroupBy(e => (
                DeviceType: NormalizeDim(e.DeviceType, "unknown"),
                UtmSource: NormalizeDim(e.UtmSource, "(direct)")))
            .Select(g => new DailyFunnelMetric
            {
                MetricDateUtc = dayStart,
                DeviceType = g.Key.DeviceType,
                UtmSource = g.Key.UtmSource,
                Sessions = CountDistinctSessions(g.Select(x => x.SessionId)),
                PageViews = g.Count(x => x.EventType == "page_view"),
                ProductViews = g.Count(x => x.EventType == "product_view"),
                AddToCartSessions = CountDistinctSessions(g.Where(x => x.EventType == "add_to_cart").Select(x => x.SessionId)),
                AddToCartEvents = g.Count(x => x.EventType == "add_to_cart"),
                CheckoutStepSessions = CountDistinctSessions(g.Where(x => x.EventType == "checkout_step").Select(x => x.SessionId)),
                CheckoutSteps = g.Count(x => x.EventType == "checkout_step"),
                PurchaseSessions = CountDistinctSessions(g.Where(x => x.EventType == "purchase").Select(x => x.SessionId)),
                PurchaseCount = g.Count(x => x.EventType == "purchase"),
                PurchaseRevenue = g.Where(x => x.EventType == "purchase").Sum(x => x.Value ?? 0m),
                UpdatedAtUtc = now
            })
            .ToList();

        // 2. DailyProductMetrics
        var productMetrics = dayEvents
            .Where(e => !string.IsNullOrWhiteSpace(e.EntityId) &&
                        (string.Equals(e.EntityType, "product", StringComparison.OrdinalIgnoreCase) ||
                         (string.IsNullOrWhiteSpace(e.EntityType) && ProductMetricEvents.Contains(e.EventType))))
            .GroupBy(e => e.EntityId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new DailyProductMetric
            {
                MetricDateUtc = dayStart,
                ProductId = Truncate(g.Key, 100),
                Impressions = g.Count(x => x.EventType == "product_impression"),
                Clicks = g.Count(x => x.EventType == "product_click"),
                QuickViews = g.Count(x => x.EventType == "product_quick_view"),
                Views = g.Count(x => x.EventType == "product_view"),
                AddToCartCount = g.Count(x => x.EventType == "add_to_cart"),
                RemoveFromCartCount = g.Count(x => x.EventType == "remove_from_cart"),
                WishlistToggles = g.Count(x => x.EventType == "wishlist_toggle"),
                PurchaseCount = g.Count(x => x.EventType == "purchase"),
                PurchaseQuantity = g.Where(x => x.EventType == "purchase").Sum(x => x.Quantity ?? 1),
                PurchaseRevenue = g.Where(x => x.EventType == "purchase").Sum(x => x.Value ?? 0m),
                UniqueSessions = CountDistinctSessions(g.Select(x => x.SessionId)),
                UpdatedAtUtc = now
            })
            .ToList();

        // 3. DailySearchMetrics
        var searchClickSessions = dayEvents
            .Where(e => e.EventType == "product_click" &&
                        !string.IsNullOrWhiteSpace(e.SessionId) &&
                        string.Equals(ExtractJsonString(e.MetadataJson, "source", "listName"), "search", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.SessionId!)
            .ToHashSet(StringComparer.Ordinal);

        var searchMetrics = dayEvents
            .Where(e => e.EventType is "search_performed" or "search")
            .Select(e => new
            {
                Term = ExtractSearchTerm(e.EntityId, e.MetadataJson),
                IsZeroResult = IsZeroResultSearch(e.MetadataJson),
                HasClickThrough = !string.IsNullOrWhiteSpace(e.SessionId) && searchClickSessions.Contains(e.SessionId!),
                e.SessionId
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.Term))
            .GroupBy(x => x.Term!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DailySearchMetric
            {
                MetricDateUtc = dayStart,
                SearchTerm = Truncate(g.Key, 200),
                SearchCount = g.Count(),
                ZeroResultCount = g.Count(x => x.IsZeroResult),
                ClickThroughCount = g.Count(x => x.HasClickThrough),
                UniqueSessions = CountDistinctSessions(g.Select(x => x.SessionId)),
                UpdatedAtUtc = now
            })
            .ToList();

        // 4. DailyBannerMetrics
        var bannerMetrics = dayEvents
            .Where(e => e.EventType is "banner_impression" or "banner_click" && !string.IsNullOrWhiteSpace(e.EntityId))
            .GroupBy(e => (
                BannerId: Truncate(e.EntityId!.Trim(), 100),
                Placement: NormalizeDim(ExtractJsonString(e.MetadataJson, "placement", "slot", "position"), "unknown", 100),
                DeviceType: NormalizeDim(e.DeviceType, "unknown", 20)))
            .Select(g => new DailyBannerMetric
            {
                MetricDateUtc = dayStart,
                BannerId = g.Key.BannerId,
                Placement = g.Key.Placement,
                DeviceType = g.Key.DeviceType,
                Impressions = g.Count(x => x.EventType == "banner_impression"),
                Clicks = g.Count(x => x.EventType == "banner_click"),
                UniqueSessions = CountDistinctSessions(g.Select(x => x.SessionId)),
                UpdatedAtUtc = now
            })
            .ToList();

        // 5. DailyWebVitals (LCP, INP, CLS, FCP, TTFB)
        var webVitalRows = dayEvents
            .Where(e => e.EventType is "web_vital" or "web_vitals" && e.Value.HasValue && e.Value.Value >= 0m)
            .Select(e => new
            {
                MetricName = NormalizeWebVitalName(e.EntityId, e.MetadataJson),
                RouteGroup = NormalizeRouteGroup(e.Path, e.MetadataJson),
                DeviceType = NormalizeDim(e.DeviceType, "unknown", 20),
                NumericValue = (double)e.Value!.Value,
                Rating = ExtractJsonString(e.MetadataJson, "rating")
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.MetricName))
            .GroupBy(x => (x.MetricName!, x.RouteGroup, x.DeviceType))
            .Select(g =>
            {
                var sorted = g.Select(x => x.NumericValue).OrderBy(v => v).ToList();
                var ratings = g.Select(x => ClassifyWebVitalRating(g.Key.Item1, x.NumericValue, x.Rating)).ToList();

                return new DailyWebVital
                {
                    MetricDateUtc = dayStart,
                    MetricName = g.Key.Item1,
                    RouteGroup = g.Key.RouteGroup,
                    DeviceType = g.Key.DeviceType,
                    SampleCount = sorted.Count,
                    AvgValue = Math.Round(sorted.Average(), 4),
                    P50Value = Math.Round(Percentile(sorted, 0.50), 4),
                    P75Value = Math.Round(Percentile(sorted, 0.75), 4),
                    P95Value = Math.Round(Percentile(sorted, 0.95), 4),
                    GoodCount = ratings.Count(r => r == "good"),
                    NeedsImprovementCount = ratings.Count(r => r == "needs-improvement"),
                    PoorCount = ratings.Count(r => r == "poor"),
                    UpdatedAtUtc = now
                };
            })
            .ToList();

        // 6. DailyCampaignMetrics
        var campaignMetrics = dayEvents
            .GroupBy(e => (
                UtmSource: NormalizeDim(e.UtmSource, "(direct)", 100),
                UtmMedium: NormalizeDim(e.UtmMedium, "(none)", 100),
                UtmCampaign: NormalizeDim(e.UtmCampaign, "(none)", 150),
                DeviceType: NormalizeDim(e.DeviceType, "unknown", 20)))
            .Select(g => new DailyCampaignMetric
            {
                MetricDateUtc = dayStart,
                UtmSource = g.Key.UtmSource,
                UtmMedium = g.Key.UtmMedium,
                UtmCampaign = g.Key.UtmCampaign,
                DeviceType = g.Key.DeviceType,
                Sessions = CountDistinctSessions(g.Select(x => x.SessionId)),
                PageViews = g.Count(x => x.EventType == "page_view"),
                AddToCartCount = g.Count(x => x.EventType == "add_to_cart"),
                CheckoutSteps = g.Count(x => x.EventType == "checkout_step"),
                PurchaseCount = g.Count(x => x.EventType == "purchase"),
                PurchaseRevenue = g.Where(x => x.EventType == "purchase").Sum(x => x.Value ?? 0m),
                UpdatedAtUtc = now
            })
            .ToList();

        // Idempotently replace that UTC day's summary rows inside a single SaveChanges call.
        db.DailyFunnelMetrics.RemoveRange(await db.DailyFunnelMetrics.AsTracking().Where(x => x.MetricDateUtc == dayStart).ToListAsync(cancellationToken));
        db.DailyProductMetrics.RemoveRange(await db.DailyProductMetrics.AsTracking().Where(x => x.MetricDateUtc == dayStart).ToListAsync(cancellationToken));
        db.DailySearchMetrics.RemoveRange(await db.DailySearchMetrics.AsTracking().Where(x => x.MetricDateUtc == dayStart).ToListAsync(cancellationToken));
        db.DailyBannerMetrics.RemoveRange(await db.DailyBannerMetrics.AsTracking().Where(x => x.MetricDateUtc == dayStart).ToListAsync(cancellationToken));
        db.DailyWebVitals.RemoveRange(await db.DailyWebVitals.AsTracking().Where(x => x.MetricDateUtc == dayStart).ToListAsync(cancellationToken));
        db.DailyCampaignMetrics.RemoveRange(await db.DailyCampaignMetrics.AsTracking().Where(x => x.MetricDateUtc == dayStart).ToListAsync(cancellationToken));

        if (funnelMetrics.Count > 0) await db.DailyFunnelMetrics.AddRangeAsync(funnelMetrics, cancellationToken);
        if (productMetrics.Count > 0) await db.DailyProductMetrics.AddRangeAsync(productMetrics, cancellationToken);
        if (searchMetrics.Count > 0) await db.DailySearchMetrics.AddRangeAsync(searchMetrics, cancellationToken);
        if (bannerMetrics.Count > 0) await db.DailyBannerMetrics.AddRangeAsync(bannerMetrics, cancellationToken);
        if (webVitalRows.Count > 0) await db.DailyWebVitals.AddRangeAsync(webVitalRows, cancellationToken);
        if (campaignMetrics.Count > 0) await db.DailyCampaignMetrics.AddRangeAsync(campaignMetrics, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        // Immediately evict cached dashboard responses so store-panel sees fresh summary rows
        _analyticsCache?.Invalidate();

        _logger.LogInformation(
            "Activity rollup completed for {Date:yyyy-MM-dd}: funnel={Funnel}, products={Products}, searches={Searches}, banners={Banners}, webVitals={WebVitals}, campaigns={Campaigns}.",
            dayStart, funnelMetrics.Count, productMetrics.Count, searchMetrics.Count, bannerMetrics.Count, webVitalRows.Count, campaignMetrics.Count);

        return new ActivityRollupRunResultDto
        {
            MetricDateUtc = dayStart,
            FunnelMetricsUpserted = funnelMetrics.Count,
            ProductMetricsUpserted = productMetrics.Count,
            SearchMetricsUpserted = searchMetrics.Count,
            BannerMetricsUpserted = bannerMetrics.Count,
            WebVitalsUpserted = webVitalRows.Count,
            CampaignMetricsUpserted = campaignMetrics.Count,
            CompletedAtUtc = DateTime.UtcNow
        };
    }

    public async Task<int> PurgeExpiredRawEventsAsync(int retentionDays = 90, int batchSize = 5000, CancellationToken cancellationToken = default)
    {
        if (retentionDays <= 0)
            return 0;

        var cutoffUtc = DateTime.UtcNow.Date.AddDays(-retentionDays);
        var totalDeleted = 0;

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        if (db.Database.IsSqlServer())
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var affected = await db.Database.ExecuteSqlRawAsync(
                    "DELETE TOP ({0}) FROM dbo.UserActivities WHERE OccurredAtUtc < {1}",
                    new object[] { Math.Clamp(batchSize, 100, 20_000), cutoffUtc },
                    cancellationToken);

                totalDeleted += affected;
                if (affected < batchSize)
                    break;
            }
            return totalDeleted;
        }

        var oldRows = await db.UserActivities
            .AsTracking()
            .Where(a => a.OccurredAtUtc < cutoffUtc)
            .Take(Math.Clamp(batchSize, 100, 20_000))
            .ToListAsync(cancellationToken);

        if (oldRows.Count == 0)
            return 0;

        db.UserActivities.RemoveRange(oldRows);
        await db.SaveChangesAsync(cancellationToken);
        return oldRows.Count;
    }

    private static int CountDistinctSessions(IEnumerable<string?> sessionIds) =>
        sessionIds.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).Distinct(StringComparer.Ordinal).Count();

    private static string NormalizeDim(string? raw, string fallback, int maxLength = 100)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        var normalized = raw.Trim().ToLowerInvariant();
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength];
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static string? NormalizeWebVitalName(string? entityId, string? metadataJson)
    {
        var raw = !string.IsNullOrWhiteSpace(entityId)
            ? entityId.Trim()
            : ExtractJsonString(metadataJson, "name", "metric", "metricName");

        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var upper = raw.Trim().ToUpperInvariant();
        return upper.Length <= 32 ? upper : upper[..32];
    }

    private static string NormalizeRouteGroup(string? path, string? metadataJson)
    {
        var fromMeta = ExtractJsonString(metadataJson, "routeGroup", "route");
        if (!string.IsNullOrWhiteSpace(fromMeta))
            return NormalizeDim(fromMeta, "other", 64);

        if (string.IsNullOrWhiteSpace(path) || path == "/")
            return "home";

        var p = path.Trim().ToLowerInvariant();
        if (p.StartsWith("/product/")) return "product";
        if (p.StartsWith("/category/")) return "category";
        if (p.StartsWith("/basket")) return "basket";
        if (p.StartsWith("/checkout")) return "checkout";
        if (p.StartsWith("/order-complete")) return "order_complete";
        return "other";
    }

    private static string ClassifyWebVitalRating(string metricName, double value, string? clientRating)
    {
        if (!string.IsNullOrWhiteSpace(clientRating))
        {
            var r = clientRating.Trim().ToLowerInvariant();
            if (r is "good" or "needs-improvement" or "poor")
                return r;
        }

        return metricName switch
        {
            "LCP" => value <= 2500 ? "good" : value <= 4000 ? "needs-improvement" : "poor",
            "INP" => value <= 200 ? "good" : value <= 500 ? "needs-improvement" : "poor",
            "FID" => value <= 100 ? "good" : value <= 300 ? "needs-improvement" : "poor",
            "CLS" => value <= 0.1 ? "good" : value <= 0.25 ? "needs-improvement" : "poor",
            "FCP" => value <= 1800 ? "good" : value <= 3000 ? "needs-improvement" : "poor",
            "TTFB" => value <= 800 ? "good" : value <= 1800 ? "needs-improvement" : "poor",
            _ => "good"
        };
    }

    private static double Percentile(IReadOnlyList<double> sortedValues, double percentile)
    {
        if (sortedValues.Count == 0)
            return 0;
        if (sortedValues.Count == 1)
            return sortedValues[0];

        var index = (sortedValues.Count - 1) * percentile;
        var lower = (int)Math.Floor(index);
        var upper = (int)Math.Ceiling(index);
        if (lower == upper)
            return sortedValues[lower];

        var weight = index - lower;
        return sortedValues[lower] * (1.0 - weight) + sortedValues[upper] * weight;
    }

    private static string? ExtractSearchTerm(string? entityId, string? metadataJson)
    {
        if (!string.IsNullOrWhiteSpace(entityId))
            return entityId.Trim().ToLowerInvariant();

        var fromMeta = ExtractJsonString(metadataJson, "query", "term", "keyword", "q");
        return string.IsNullOrWhiteSpace(fromMeta) ? null : fromMeta.Trim().ToLowerInvariant();
    }

    private static string? ExtractJsonString(string? metadataJson, params string[] candidateKeys)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            foreach (var key in candidateKeys)
            {
                if (root.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
                {
                    var val = prop.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                        return val;
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed metadata JSON
        }

        return null;
    }

    private static bool IsZeroResultSearch(string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (root.TryGetProperty("zeroResults", out var zr) && zr.ValueKind == JsonValueKind.True)
                return true;

            if (root.TryGetProperty("resultCount", out var rc) && rc.TryGetInt32(out var count))
                return count == 0;

            if (root.TryGetProperty("resultsCount", out var rsc) && rsc.TryGetInt32(out var count2))
                return count2 == 0;
        }
        catch (JsonException)
        {
            // Ignore malformed metadata JSON
        }

        return false;
    }
}
