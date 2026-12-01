using System.Text.Json;
using Application.DTOs;
using Application.Interfaces;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

/// <summary>
/// Aggregates raw UserActivities rows for a UTC calendar day into compact
/// DailyProductMetrics, DailyCampaignMetrics, and DailySearchTerms tables that
/// serve store-panel dashboards in milliseconds, plus provides chunked retention cleanup.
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

    public ActivityRollupService(
        IDbContextFactory<ActivityDbContext> dbContextFactory,
        ILogger<ActivityRollupService> logger)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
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
                a.UtmSource,
                a.UtmMedium,
                a.UtmCampaign,
                a.MetadataJson
            })
            .ToListAsync(cancellationToken);

        // 1. DailyProductMetrics
        var productMetrics = dayEvents
            .Where(e => !string.IsNullOrWhiteSpace(e.EntityId) &&
                        (string.Equals(e.EntityType, "product", StringComparison.OrdinalIgnoreCase) ||
                         (string.IsNullOrWhiteSpace(e.EntityType) && ProductMetricEvents.Contains(e.EventType))))
            .GroupBy(e => e.EntityId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new DailyProductMetric
            {
                MetricDateUtc = dayStart,
                ProductId = g.Key,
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
                UniqueSessions = g.Where(x => !string.IsNullOrWhiteSpace(x.SessionId))
                    .Select(x => x.SessionId!)
                    .Distinct(StringComparer.Ordinal)
                    .Count(),
                UpdatedAtUtc = now
            })
            .ToList();

        // 2. DailyCampaignMetrics
        var campaignMetrics = dayEvents
            .GroupBy(e => (
                UtmSource: string.IsNullOrWhiteSpace(e.UtmSource) ? "(direct)" : e.UtmSource.Trim().ToLowerInvariant(),
                UtmMedium: string.IsNullOrWhiteSpace(e.UtmMedium) ? "(none)" : e.UtmMedium.Trim().ToLowerInvariant(),
                UtmCampaign: string.IsNullOrWhiteSpace(e.UtmCampaign) ? "(none)" : e.UtmCampaign.Trim().ToLowerInvariant(),
                DeviceType: string.IsNullOrWhiteSpace(e.DeviceType) ? "unknown" : e.DeviceType.Trim().ToLowerInvariant()))
            .Select(g => new DailyCampaignMetric
            {
                MetricDateUtc = dayStart,
                UtmSource = g.Key.UtmSource,
                UtmMedium = g.Key.UtmMedium,
                UtmCampaign = g.Key.UtmCampaign,
                DeviceType = g.Key.DeviceType,
                Sessions = g.Where(x => !string.IsNullOrWhiteSpace(x.SessionId))
                    .Select(x => x.SessionId!)
                    .Distinct(StringComparer.Ordinal)
                    .Count(),
                PageViews = g.Count(x => x.EventType == "page_view"),
                AddToCartCount = g.Count(x => x.EventType == "add_to_cart"),
                CheckoutSteps = g.Count(x => x.EventType == "checkout_step"),
                PurchaseCount = g.Count(x => x.EventType == "purchase"),
                PurchaseRevenue = g.Where(x => x.EventType == "purchase").Sum(x => x.Value ?? 0m),
                UpdatedAtUtc = now
            })
            .ToList();

        // 3. DailySearchTerms
        var searchRows = dayEvents
            .Where(e => e.EventType is "search_performed" or "search")
            .Select(e => new
            {
                Term = ExtractSearchTerm(e.EntityId, e.MetadataJson),
                IsZeroResult = IsZeroResultSearch(e.MetadataJson),
                e.SessionId
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.Term))
            .GroupBy(x => x.Term!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DailySearchTerm
            {
                MetricDateUtc = dayStart,
                SearchTerm = g.Key.Length <= 200 ? g.Key : g.Key[..200],
                SearchCount = g.Count(),
                ZeroResultCount = g.Count(x => x.IsZeroResult),
                ClickThroughCount = 0,
                UniqueSessions = g.Where(x => !string.IsNullOrWhiteSpace(x.SessionId))
                    .Select(x => x.SessionId!)
                    .Distinct(StringComparer.Ordinal)
                    .Count(),
                UpdatedAtUtc = now
            })
            .ToList();

        // Replace that day's rollups idempotently in a single SaveChanges call.
        var existingProducts = await db.DailyProductMetrics
            .AsTracking()
            .Where(x => x.MetricDateUtc == dayStart)
            .ToListAsync(cancellationToken);
        var existingCampaigns = await db.DailyCampaignMetrics
            .AsTracking()
            .Where(x => x.MetricDateUtc == dayStart)
            .ToListAsync(cancellationToken);
        var existingSearches = await db.DailySearchTerms
            .AsTracking()
            .Where(x => x.MetricDateUtc == dayStart)
            .ToListAsync(cancellationToken);

        db.DailyProductMetrics.RemoveRange(existingProducts);
        db.DailyCampaignMetrics.RemoveRange(existingCampaigns);
        db.DailySearchTerms.RemoveRange(existingSearches);

        if (productMetrics.Count > 0)
            await db.DailyProductMetrics.AddRangeAsync(productMetrics, cancellationToken);
        if (campaignMetrics.Count > 0)
            await db.DailyCampaignMetrics.AddRangeAsync(campaignMetrics, cancellationToken);
        if (searchRows.Count > 0)
            await db.DailySearchTerms.AddRangeAsync(searchRows, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Activity rollup completed for {Date:yyyy-MM-dd}: {Products} product metrics, {Campaigns} campaign metrics, {Searches} search terms.",
            dayStart, productMetrics.Count, campaignMetrics.Count, searchRows.Count);

        return new ActivityRollupRunResultDto
        {
            MetricDateUtc = dayStart,
            ProductMetricsUpserted = productMetrics.Count,
            CampaignMetricsUpserted = campaignMetrics.Count,
            SearchTermsUpserted = searchRows.Count,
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

        // EF Core provider fallback (SQLite/InMemory)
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

    private static string? ExtractSearchTerm(string? entityId, string? metadataJson)
    {
        if (!string.IsNullOrWhiteSpace(entityId))
            return entityId.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(metadataJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            foreach (var key in new[] { "query", "term", "keyword", "q" })
            {
                if (root.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
                {
                    var val = prop.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                        return val.ToLowerInvariant();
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
