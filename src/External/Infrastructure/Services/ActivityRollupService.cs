using System.Text.Json;
using Application.Common;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

/// <summary>
/// Scheduled CQRS rollup service that aggregates raw UserActivities (+ transactional enrichment
/// from Orders/OrderItems, Products, Banners, and UserAnonymousLinks) for a UTC day into compact
/// summary tables (DailyFunnelMetrics, DailyProductMetrics, DailySearchMetrics, DailyBannerMetrics,
/// DailyWebVitals, DailyCampaignMetrics, DailyUserMetrics, DailyCheckoutStepMetrics,
/// DailyCheckoutFrictionMetrics, DailyFilterGapMetrics, DailyPricingStrategyMetrics, DailyPromoMetrics)
/// and invalidates the analytics read cache.
/// </summary>
public sealed class ActivityRollupService : IActivityRollupService
{
    private static readonly HashSet<string> ProductMetricEvents = new(StringComparer.Ordinal)
    {
        "product_impression",
        "product_click",
        "product_quick_view",
        "product_view",
        "product_variant_select",
        "add_to_cart",
        "remove_from_cart",
        "wishlist_toggle",
        "purchase"
    };

    private static readonly (string MetadataKey, string MetricName)[] BundledWebVitalKeys =
    {
        ("lcpMs", "LCP"),
        ("ttfbMs", "TTFB"),
        ("cls", "CLS"),
        ("inpMs", "INP"),
        ("fcpMs", "FCP")
    };

    private static readonly Dictionary<int, string> DefaultCheckoutStepLabels = new()
    {
        [0] = "دروازه احراز هویت (auth_gate)",
        [1] = "اطلاعات ارسال و آدرس",
        [2] = "شیوه ارسال و زمان تحویل",
        [3] = "بازبینی نهایی و پرداخت"
    };

    private readonly IDbContextFactory<ActivityDbContext> _dbContextFactory;
    private readonly ILogger<ActivityRollupService> _logger;
    private readonly IActivityAnalyticsCache? _analyticsCache;
    private readonly IServiceScopeFactory? _scopeFactory;

    public ActivityRollupService(
        IDbContextFactory<ActivityDbContext> dbContextFactory,
        ILogger<ActivityRollupService> logger,
        IActivityAnalyticsCache? analyticsCache = null,
        IServiceScopeFactory? scopeFactory = null)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _analyticsCache = analyticsCache;
        _scopeFactory = scopeFactory;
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
            .Select(a => new RawEventRow(
                string.IsNullOrEmpty(a.EventType) ? a.Action : a.EventType,
                a.UserId,
                a.AnonymousId,
                a.SessionId,
                a.EntityType,
                a.EntityId,
                a.DeviceType,
                a.Value,
                a.Quantity,
                a.Path,
                a.UtmSource,
                a.UtmMedium,
                a.UtmCampaign,
                a.OccurredAtUtc,
                a.MetadataJson))
            .ToListAsync(cancellationToken);

        var dayAnonIds = dayEvents
            .Where(e => !string.IsNullOrWhiteSpace(e.AnonymousId))
            .Select(e => e.AnonymousId!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var anonToUserMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (dayAnonIds.Count > 0)
        {
            var anonLinks = await db.UserAnonymousLinks
                .AsNoTracking()
                .Where(l => dayAnonIds.Contains(l.AnonymousId))
                .OrderByDescending(l => l.LastSeenAtUtc)
                .Select(l => new { l.AnonymousId, l.UserId })
                .ToListAsync(cancellationToken);

            foreach (var link in anonLinks)
            {
                if (!string.IsNullOrWhiteSpace(link.AnonymousId) && !string.IsNullOrWhiteSpace(link.UserId))
                    anonToUserMap.TryAdd(link.AnonymousId.Trim(), link.UserId.Trim());
            }
        }
        foreach (var e in dayEvents.OrderByDescending(x => x.OccurredAtUtc))
        {
            if (!string.IsNullOrWhiteSpace(e.AnonymousId) && !string.IsNullOrWhiteSpace(e.UserId))
                anonToUserMap.TryAdd(e.AnonymousId.Trim(), e.UserId.Trim());
        }

        // Pull transactional Orders/OrderItems, Products, and Banners once for enrichment/attribution
        var enrichment = await LoadTransactionalEnrichmentAsync(dayStart, dayEnd, dayEvents, cancellationToken);

        // Build event-based vs order-based purchase attribution per product & strategy
        var purchaseAttribution = BuildPurchaseAttribution(dayEvents, enrichment);

        // 1. Checkout steps & checkout friction rollups
        var (checkoutStepRows, checkoutFrictionRows, funnelStepSessionsByBucket, funnelFrictionByBucket) =
            BuildCheckoutRollups(dayEvents, dayStart, now);

        // 2. DailyFunnelMetrics (including step0..3 session counts & friction counts)
        var funnelMetrics = dayEvents
            .GroupBy(e => (
                DeviceType: NormalizeDim(e.DeviceType, "unknown"),
                UtmSource: NormalizeDim(e.UtmSource, "(direct)")))
            .Select(g =>
            {
                funnelStepSessionsByBucket.TryGetValue(g.Key, out var stepSessions);
                funnelFrictionByBucket.TryGetValue(g.Key, out var frictionCount);

                return new DailyFunnelMetric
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
                    Step0Sessions = stepSessions != null && stepSessions.TryGetValue(0, out var s0) ? s0.Count : 0,
                    Step1Sessions = stepSessions != null && stepSessions.TryGetValue(1, out var s1) ? s1.Count : 0,
                    Step2Sessions = stepSessions != null && stepSessions.TryGetValue(2, out var s2) ? s2.Count : 0,
                    Step3Sessions = stepSessions != null && stepSessions.TryGetValue(3, out var s3) ? s3.Count : 0,
                    FrictionEvents = frictionCount,
                    PurchaseSessions = CountDistinctSessions(g.Where(x => x.EventType == "purchase").Select(x => x.SessionId)),
                    PurchaseCount = g.Count(x => x.EventType == "purchase"),
                    PurchaseRevenue = g.Where(x => x.EventType == "purchase").Sum(x => x.Value ?? 0m),
                    UpdatedAtUtc = now
                };
            })
            .ToList();

        // 3. DailyProductMetrics (P1 fix: real purchase attribution + P3 enrichment + OOS variant signals)
        var productMetrics = BuildProductMetrics(dayEvents, dayStart, now, enrichment, purchaseAttribution);

        // 4. DailySearchMetrics (P2 fix: check isZeroResult + zeroResults + resultCount == 0)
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
                IsZeroResult = IsZeroResultSearch(e.MetadataJson, e.Quantity),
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

        // 5. DailyBannerMetrics (enriched bannerName + last-touch session purchase attribution)
        var bannerMetrics = BuildBannerMetrics(dayEvents, dayStart, now, enrichment);

        // 6. DailyWebVitals (P1 fix: expand bundled { lcpMs, ttfbMs, cls, inpMs, fcpMs } metadata!)
        var webVitalRows = BuildWebVitalMetrics(dayEvents, dayStart, now);

        // 7. DailyCampaignMetrics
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

        // 8. DailyUserMetrics (stitched anonymous + authenticated visitor behavior)
        var userMetrics = BuildUserMetrics(dayEvents, dayStart, now, anonToUserMap);

        // 9. DailyFilterGapMetrics (filter_applied zero-result EAV + brand demand)
        var filterGapMetrics = BuildFilterGapMetrics(dayEvents, dayStart, now);

        // 10. DailyPricingStrategyMetrics & DailyPromoMetrics
        var pricingStrategyMetrics = BuildPricingStrategyMetrics(dayEvents, dayStart, now, enrichment, purchaseAttribution);
        var promoMetrics = BuildPromoMetrics(dayEvents, dayStart, now);

        // Idempotently replace that UTC day's summary rows using set-based ExecuteDeleteAsync
        // (avoids loading/deleting thousands of tracked rows over the WAN), then insert in 1 SaveChanges.
        await db.DailyFunnelMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyProductMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailySearchMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyBannerMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyWebVitals.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyCampaignMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyUserMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyCheckoutStepMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyCheckoutFrictionMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyFilterGapMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyPricingStrategyMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);
        await db.DailyPromoMetrics.Where(x => x.MetricDateUtc == dayStart).ExecuteDeleteAsync(cancellationToken);

        if (funnelMetrics.Count > 0) await db.DailyFunnelMetrics.AddRangeAsync(funnelMetrics, cancellationToken);
        if (productMetrics.Count > 0) await db.DailyProductMetrics.AddRangeAsync(productMetrics, cancellationToken);
        if (searchMetrics.Count > 0) await db.DailySearchMetrics.AddRangeAsync(searchMetrics, cancellationToken);
        if (bannerMetrics.Count > 0) await db.DailyBannerMetrics.AddRangeAsync(bannerMetrics, cancellationToken);
        if (webVitalRows.Count > 0) await db.DailyWebVitals.AddRangeAsync(webVitalRows, cancellationToken);
        if (campaignMetrics.Count > 0) await db.DailyCampaignMetrics.AddRangeAsync(campaignMetrics, cancellationToken);
        if (userMetrics.Count > 0) await db.DailyUserMetrics.AddRangeAsync(userMetrics, cancellationToken);
        if (checkoutStepRows.Count > 0) await db.DailyCheckoutStepMetrics.AddRangeAsync(checkoutStepRows, cancellationToken);
        if (checkoutFrictionRows.Count > 0) await db.DailyCheckoutFrictionMetrics.AddRangeAsync(checkoutFrictionRows, cancellationToken);
        if (filterGapMetrics.Count > 0) await db.DailyFilterGapMetrics.AddRangeAsync(filterGapMetrics, cancellationToken);
        if (pricingStrategyMetrics.Count > 0) await db.DailyPricingStrategyMetrics.AddRangeAsync(pricingStrategyMetrics, cancellationToken);
        if (promoMetrics.Count > 0) await db.DailyPromoMetrics.AddRangeAsync(promoMetrics, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);

        // Immediately evict cached dashboard responses so store-panel sees fresh summary rows
        _analyticsCache?.Invalidate();

        _logger.LogInformation(
            "Activity rollup completed for {Date:yyyy-MM-dd}: funnel={Funnel}, products={Products}, searches={Searches}, banners={Banners}, webVitals={WebVitals}, users={Users}, filterGaps={FilterGaps}.",
            dayStart, funnelMetrics.Count, productMetrics.Count, searchMetrics.Count, bannerMetrics.Count, webVitalRows.Count, userMetrics.Count, filterGapMetrics.Count);

        return new ActivityRollupRunResultDto
        {
            MetricDateUtc = dayStart,
            FunnelMetricsUpserted = funnelMetrics.Count,
            ProductMetricsUpserted = productMetrics.Count,
            SearchMetricsUpserted = searchMetrics.Count,
            BannerMetricsUpserted = bannerMetrics.Count,
            WebVitalsUpserted = webVitalRows.Count,
            CampaignMetricsUpserted = campaignMetrics.Count,
            UserMetricsUpserted = userMetrics.Count,
            CheckoutStepMetricsUpserted = checkoutStepRows.Count,
            CheckoutFrictionMetricsUpserted = checkoutFrictionRows.Count,
            FilterGapMetricsUpserted = filterGapMetrics.Count,
            PricingStrategyMetricsUpserted = pricingStrategyMetrics.Count,
            PromoMetricsUpserted = promoMetrics.Count,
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

    public async Task<int> NullExpiredIpAddressesAsync(int ipRetentionDays = 30, CancellationToken cancellationToken = default)
    {
        if (ipRetentionDays <= 0)
            return 0;

        var cutoffUtc = DateTime.UtcNow.Date.AddDays(-ipRetentionDays);
        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        return await db.UserActivities
            .Where(a => a.IpAddress != null && a.OccurredAtUtc < cutoffUtc)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(a => a.IpAddress, (string?)null),
                cancellationToken);
    }

    private sealed record RawEventRow(
        string EventType,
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
        DateTime OccurredAtUtc,
        string? MetadataJson);

    private sealed record ProductSnapshot(
        string ProductId,
        string Name,
        string? CategoryName,
        string? CoverImage,
        bool InStock,
        bool HasIntroduction,
        string PricingStrategy,
        decimal UnitPrice);

    private sealed record OrderItemSnapshot(
        string OrderId,
        string ProductId,
        int Quantity,
        decimal Revenue);

    private sealed record OrderSnapshot(
        string OrderId,
        decimal TotalRevenue,
        List<OrderItemSnapshot> Items);

    private sealed class TransactionalEnrichment
    {
        public Dictionary<string, ProductSnapshot> Products { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Banners { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, OrderSnapshot> OrdersForDay { get; } = new(StringComparer.Ordinal);
        public HashSet<string> KnownOrderIdsOutsideDay { get; } = new(StringComparer.Ordinal);
    }

    private async Task<TransactionalEnrichment> LoadTransactionalEnrichmentAsync(
        DateTime dayStart,
        DateTime dayEnd,
        IReadOnlyList<RawEventRow> dayEvents,
        CancellationToken cancellationToken)
    {
        var result = new TransactionalEnrichment();
        if (_scopeFactory == null)
            return result;

        using var scope = _scopeFactory.CreateScope();
        var appDb = scope.ServiceProvider.GetService<AppDbContext>();
        if (appDb == null)
            return result;

        var imageHelper = scope.ServiceProvider.GetService<IImageHelper>();

        // 1. Load non-cancelled Orders for [dayStart, dayEnd) + check referenced order IDs
        var purchaseOrderIds = dayEvents
            .Where(e => e.EventType == "purchase" &&
                        string.Equals(e.EntityType, "order", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(e.EntityId))
            .Select(e => e.EntityId!.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var dayOrders = await appDb.Orders
            .AsNoTracking()
            .Where(o => !o.IsDeleted &&
                        o.Status != OrderStatus.Cancelled &&
                        o.CreatedTime >= dayStart &&
                        o.CreatedTime < dayEnd)
            .Select(o => new
            {
                o.Id,
                o.DiscountAmount,
                Items = o.Items
                    .Where(i => !i.IsDeleted)
                    .Select(i => new
                    {
                        i.ProductId,
                        i.Quantity,
                        i.UnitPrice,
                        i.DiscountedPrice
                    })
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        foreach (var order in dayOrders)
        {
            var items = order.Items.Select(i =>
            {
                var unit = i.DiscountedPrice > 0 ? i.DiscountedPrice : i.UnitPrice;
                var rev = Math.Round(i.Quantity * unit, 2, MidpointRounding.AwayFromZero);
                return new OrderItemSnapshot(
                    order.Id,
                    i.ProductId.ToString(),
                    Math.Max(1, (int)Math.Round(i.Quantity, MidpointRounding.AwayFromZero)),
                    rev);
            }).ToList();

            var orderTotal = Math.Max(0m, items.Sum(x => x.Revenue) - order.DiscountAmount);
            result.OrdersForDay[order.Id] = new OrderSnapshot(order.Id, orderTotal, items);
        }

        var missingOrderIds = purchaseOrderIds.Where(id => !result.OrdersForDay.ContainsKey(id)).ToList();
        if (missingOrderIds.Count > 0)
        {
            var existingOutsideIds = await appDb.Orders
                .AsNoTracking()
                .Where(o => !o.IsDeleted && missingOrderIds.Contains(o.Id))
                .Select(o => o.Id)
                .ToListAsync(cancellationToken);

            foreach (var id in existingOutsideIds)
                result.KnownOrderIdsOutsideDay.Add(id);
        }

        // 2. Collect all distinct product IDs referenced by events or day orders
        var productIdStrings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in dayEvents)
        {
            if (!string.IsNullOrWhiteSpace(e.EntityId) &&
                (string.Equals(e.EntityType, "product", StringComparison.OrdinalIgnoreCase) ||
                 (string.IsNullOrWhiteSpace(e.EntityType) && ProductMetricEvents.Contains(e.EventType))))
            {
                productIdStrings.Add(e.EntityId.Trim());
            }

            if (e.EventType == "purchase")
            {
                foreach (var pid in ExtractProductIdsFromMetadata(e.MetadataJson))
                    productIdStrings.Add(pid);
            }
        }

        foreach (var order in result.OrdersForDay.Values)
        {
            foreach (var item in order.Items)
                productIdStrings.Add(item.ProductId);
        }

        var numericProductIds = productIdStrings
            .Select(s => long.TryParse(s, out var id) ? id : (long?)null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        if (numericProductIds.Count > 0)
        {
            var productRows = await appDb.Products
                .AsNoTracking()
                .Where(p => !p.IsDeleted && numericProductIds.Contains(p.Id))
                .Select(p => new
                {
                    p.Id,
                    p.Name,
                    CategoryName = p.Category != null ? p.Category.Name : null,
                    p.PricingStrategy,
                    p.Availability,
                    PrimaryImage = p.Images
                        .Where(i => !i.IsDeleted)
                        .OrderByDescending(i => i.IsPrimary)
                        .ThenBy(i => i.Id)
                        .Select(i => i.ImageUrl)
                        .FirstOrDefault(),
                    HasIntroduction = p.ContentBlocks.Any(b => !b.IsDeleted),
                    HasStocks = p.Stocks.Any(s => !s.IsDeleted),
                    StockQty = p.Stocks.Where(s => !s.IsDeleted).Sum(s => (int?)(s.Quantity - s.ReservedQuantity)) ?? 0,
                    BatchQty = p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0,
                    Batches = p.Batches
                        .Where(b => !b.IsDeleted)
                        .Select(b => new ProductBatchPriceSnapshot(
                            b.Id, b.SellingPrice, b.CostPrice, b.EffectiveDate, b.CreatedTime, b.Quantity, b.SoldQuantity, b.IsDeleted))
                        .ToList()
                })
                .ToListAsync(cancellationToken);

            foreach (var p in productRows)
            {
                var strategy = ProductPricingCalculator.NormalizeStrategy(p.PricingStrategy);
                var price = ProductPricingCalculator.ResolveDisplayPrice(strategy, p.Batches);
                var effectiveStock = p.HasStocks ? p.StockQty : p.BatchQty;
                var inStock = effectiveStock > 0 &&
                              p.Availability != ProductAvailability.OutOfStock &&
                              p.Availability != ProductAvailability.Unavailable &&
                              p.Availability != ProductAvailability.Discontinued;

                var normalizedCover = NormalizeCoverThumbnail(p.PrimaryImage, imageHelper);

                result.Products[p.Id.ToString()] = new ProductSnapshot(
                    p.Id.ToString(),
                    p.Name,
                    p.CategoryName,
                    normalizedCover,
                    inStock,
                    p.HasIntroduction,
                    strategy,
                    Math.Round(price, 2, MidpointRounding.AwayFromZero));
            }
        }

        // 3. Collect all numeric BannerIds
        var bannerIds = dayEvents
            .Where(e => e.EventType is "banner_impression" or "banner_click" && !string.IsNullOrWhiteSpace(e.EntityId))
            .Select(e => int.TryParse(e.EntityId!.Trim(), out var id) ? id : (int?)null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        if (bannerIds.Count > 0)
        {
            var banners = await appDb.Banners
                .AsNoTracking()
                .Where(b => !b.IsDeleted && bannerIds.Contains(b.Id))
                .Select(b => new { b.Id, b.Name })
                .ToListAsync(cancellationToken);

            foreach (var b in banners)
            {
                if (!string.IsNullOrWhiteSpace(b.Name))
                    result.Banners[b.Id.ToString()] = b.Name.Trim();
            }
        }

        return result;
    }

    private sealed class ProductPurchaseAggregate
    {
        public HashSet<string> DistinctOrders { get; } = new(StringComparer.Ordinal);
        public int EventPurchaseCount { get; set; }
        public int TotalQuantity { get; set; }
        public decimal TotalRevenue { get; set; }
        public HashSet<string> Sessions { get; } = new(StringComparer.Ordinal);
    }

    private sealed class PurchaseAttributionResult
    {
        public Dictionary<string, ProductPurchaseAggregate> ByProduct { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, (HashSet<string> DistinctOrders, int DirectEvents, decimal Revenue)> ByStrategy { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static PurchaseAttributionResult BuildPurchaseAttribution(
        IReadOnlyList<RawEventRow> dayEvents,
        TransactionalEnrichment enrichment)
    {
        var result = new PurchaseAttributionResult();

        // Map OrderId -> SessionId from purchase events so Sessions merge accurately
        var orderSessionMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in dayEvents)
        {
            if (e.EventType == "purchase" &&
                string.Equals(e.EntityType, "order", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(e.EntityId) &&
                !string.IsNullOrWhiteSpace(e.SessionId))
            {
                orderSessionMap.TryAdd(e.EntityId.Trim(), e.SessionId!);
            }
        }

        ProductPurchaseAggregate EnsureProduct(string pid)
        {
            if (!result.ByProduct.TryGetValue(pid, out var agg))
            {
                agg = new ProductPurchaseAggregate();
                result.ByProduct[pid] = agg;
            }
            return agg;
        }

        void AddStrategyRevenue(string strategy, string? orderId, decimal revenue)
        {
            var key = ProductPricingCalculator.NormalizeStrategy(strategy);
            if (!result.ByStrategy.TryGetValue(key, out var cur))
            {
                cur = (new HashSet<string>(StringComparer.Ordinal), 0, 0m);
            }

            if (!string.IsNullOrWhiteSpace(orderId))
                cur.DistinctOrders.Add(orderId);
            else
                cur.DirectEvents++;

            cur.Revenue += revenue;
            result.ByStrategy[key] = cur;
        }

        // A. Authoritative Orders / OrderItems from AppDbContext for [dayStart, dayEnd)
        foreach (var order in enrichment.OrdersForDay.Values)
        {
            orderSessionMap.TryGetValue(order.OrderId, out var sessionId);

            foreach (var item in order.Items)
            {
                var agg = EnsureProduct(item.ProductId);
                agg.DistinctOrders.Add(order.OrderId);
                agg.TotalQuantity += item.Quantity;
                agg.TotalRevenue += item.Revenue;
                if (!string.IsNullOrWhiteSpace(sessionId))
                    agg.Sessions.Add(sessionId);

                if (enrichment.Products.TryGetValue(item.ProductId, out var prodSnap))
                    AddStrategyRevenue(prodSnap.PricingStrategy, order.OrderId, item.Revenue);
                else
                    AddStrategyRevenue("unknown", order.OrderId, item.Revenue);
            }
        }

        // B. Fallback for telemetry-only purchase events (or direct EntityType == "product" purchases)
        foreach (var e in dayEvents)
        {
            if (e.EventType != "purchase")
                continue;

            var entityType = e.EntityType?.Trim().ToLowerInvariant();
            if (entityType == "order" && !string.IsNullOrWhiteSpace(e.EntityId))
            {
                var orderId = e.EntityId.Trim();
                // Already attributed via OrderItems or belongs to another UTC day
                if (enrichment.OrdersForDay.ContainsKey(orderId) ||
                    enrichment.KnownOrderIdsOutsideDay.Contains(orderId))
                {
                    continue;
                }

                var productIds = ExtractProductIdsFromMetadata(e.MetadataJson);
                if (productIds.Count == 0)
                    continue;

                var totalRev = e.Value ?? 0m;
                var perProductRev = Math.Round(totalRev / productIds.Count, 2, MidpointRounding.AwayFromZero);
                var perProductQty = Math.Max(1, (e.Quantity ?? productIds.Count) / productIds.Count);

                foreach (var pid in productIds)
                {
                    var agg = EnsureProduct(pid);
                    agg.DistinctOrders.Add(orderId);
                    agg.TotalQuantity += perProductQty;
                    agg.TotalRevenue += perProductRev;
                    if (!string.IsNullOrWhiteSpace(e.SessionId))
                        agg.Sessions.Add(e.SessionId!);

                    var strategy = ExtractJsonString(e.MetadataJson, "pricingStrategy")
                        ?? (enrichment.Products.TryGetValue(pid, out var prodSnap) ? prodSnap.PricingStrategy : "unknown");
                    AddStrategyRevenue(strategy, orderId, perProductRev);
                }
            }
            else if ((entityType == "product" || string.IsNullOrWhiteSpace(entityType)) &&
                     !string.IsNullOrWhiteSpace(e.EntityId))
            {
                // Avoid double counting if AppDbContext Orders already attributed this product+session
                var pid = e.EntityId.Trim();
                var agg = EnsureProduct(pid);
                if (agg.DistinctOrders.Count == 0)
                {
                    agg.EventPurchaseCount += 1;
                    agg.TotalQuantity += Math.Max(1, e.Quantity ?? 1);
                    agg.TotalRevenue += e.Value ?? 0m;
                    if (!string.IsNullOrWhiteSpace(e.SessionId))
                        agg.Sessions.Add(e.SessionId!);

                    var strategy = ExtractJsonString(e.MetadataJson, "pricingStrategy")
                        ?? (enrichment.Products.TryGetValue(pid, out var prodSnap) ? prodSnap.PricingStrategy : "unknown");
                    AddStrategyRevenue(strategy, null, e.Value ?? 0m);
                }
            }
        }

        return result;
    }

    private static List<DailyProductMetric> BuildProductMetrics(
        IReadOnlyList<RawEventRow> dayEvents,
        DateTime dayStart,
        DateTime now,
        TransactionalEnrichment enrichment,
        PurchaseAttributionResult purchaseAttribution)
    {
        var eventBuckets = dayEvents
            .Where(e => !string.IsNullOrWhiteSpace(e.EntityId) &&
                        (string.Equals(e.EntityType, "product", StringComparison.OrdinalIgnoreCase) ||
                         (string.IsNullOrWhiteSpace(e.EntityType) && ProductMetricEvents.Contains(e.EventType))))
            .GroupBy(e => e.EntityId!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var allProductIds = new HashSet<string>(eventBuckets.Keys, StringComparer.OrdinalIgnoreCase);
        foreach (var pid in purchaseAttribution.ByProduct.Keys)
            allProductIds.Add(pid);

        var results = new List<DailyProductMetric>(allProductIds.Count);

        foreach (var pid in allProductIds)
        {
            eventBuckets.TryGetValue(pid, out var events);
            events ??= new List<RawEventRow>();

            purchaseAttribution.ByProduct.TryGetValue(pid, out var purchaseAgg);
            enrichment.Products.TryGetValue(pid, out var prodSnap);

            var sessions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in events)
            {
                if (!string.IsNullOrWhiteSpace(e.SessionId))
                    sessions.Add(e.SessionId!);
            }
            if (purchaseAgg != null)
            {
                foreach (var s in purchaseAgg.Sessions)
                    sessions.Add(s);
            }

            // Metadata fallbacks from recent events on that day when Orders/Products aren't in scope
            var latestMetaEvent = events
                .OrderByDescending(e => e.EventType == "product_view")
                .ThenByDescending(e => e.OccurredAtUtc)
                .FirstOrDefault();

            var metaCategory = latestMetaEvent != null
                ? ExtractJsonString(latestMetaEvent.MetadataJson, "category", "categoryName", "categorySlug")
                : null;
            var metaName = latestMetaEvent != null
                ? ExtractJsonString(latestMetaEvent.MetadataJson, "productName", "title")
                : null;
            var metaStrategy = latestMetaEvent != null
                ? ExtractJsonString(latestMetaEvent.MetadataJson, "pricingStrategy")
                : null;
            var metaHasIntro = latestMetaEvent != null
                ? ExtractJsonBool(latestMetaEvent.MetadataJson, "hasIntroduction")
                : null;
            var metaInStock = latestMetaEvent != null
                ? ExtractJsonBool(latestMetaEvent.MetadataJson, "inStock")
                : null;

            var oosVariantSelects = events.Count(e =>
                e.EventType == "product_variant_select" &&
                ExtractJsonBool(e.MetadataJson, "inStock") == false);

            var purchaseCount = purchaseAgg != null
                ? purchaseAgg.DistinctOrders.Count + purchaseAgg.EventPurchaseCount
                : 0;

            results.Add(new DailyProductMetric
            {
                MetricDateUtc = dayStart,
                ProductId = Truncate(pid, 100),
                ProductName = TruncateNullable(prodSnap?.Name ?? metaName, 300),
                CategoryName = TruncateNullable(prodSnap?.CategoryName ?? metaCategory, 200),
                CoverImage = TruncateNullable(prodSnap?.CoverImage, 500),
                InStock = prodSnap?.InStock ?? metaInStock ?? true,
                HasIntroduction = prodSnap?.HasIntroduction ?? metaHasIntro ?? false,
                PricingStrategy = TruncateNullable(prodSnap?.PricingStrategy ?? metaStrategy?.Trim().ToLowerInvariant(), 30),
                UnitPrice = prodSnap?.UnitPrice ?? (latestMetaEvent?.Value is > 0 ? latestMetaEvent.Value : null),
                OosVariantSelectCount = oosVariantSelects,
                Impressions = events.Count(e => e.EventType == "product_impression"),
                Clicks = events.Count(e => e.EventType == "product_click"),
                QuickViews = events.Count(e => e.EventType == "product_quick_view"),
                Views = events.Count(e => e.EventType == "product_view"),
                AddToCartCount = events.Count(e => e.EventType == "add_to_cart"),
                RemoveFromCartCount = events.Count(e => e.EventType == "remove_from_cart"),
                WishlistToggles = events.Count(e => e.EventType == "wishlist_toggle"),
                PurchaseCount = purchaseCount,
                PurchaseQuantity = purchaseAgg?.TotalQuantity ?? 0,
                PurchaseRevenue = purchaseAgg?.TotalRevenue ?? 0m,
                UniqueSessions = sessions.Count,
                UpdatedAtUtc = now
            });
        }

        return results;
    }

    private static List<DailyBannerMetric> BuildBannerMetrics(
        IReadOnlyList<RawEventRow> dayEvents,
        DateTime dayStart,
        DateTime now,
        TransactionalEnrichment enrichment)
    {
        var bannerClicks = dayEvents
            .Where(e => e.EventType == "banner_click" &&
                        !string.IsNullOrWhiteSpace(e.EntityId) &&
                        !string.IsNullOrWhiteSpace(e.SessionId))
            .Select(e => new
            {
                BannerId = Truncate(e.EntityId!.Trim(), 100),
                Placement = NormalizeDim(ExtractJsonString(e.MetadataJson, "placement", "slot", "position"), "unknown", 100),
                DeviceType = NormalizeDim(e.DeviceType, "unknown", 20),
                SessionId = e.SessionId!,
                e.OccurredAtUtc
            })
            .ToList();

        var clicksBySession = bannerClicks
            .GroupBy(c => c.SessionId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.OccurredAtUtc).ToList(), StringComparer.Ordinal);

        // Last-touch click attribution from session purchases
        var attributedByBanner = new Dictionary<(string BannerId, string Placement, string DeviceType), (int Orders, decimal Revenue)>();
        foreach (var purchase in dayEvents.Where(e => e.EventType == "purchase" && !string.IsNullOrWhiteSpace(e.SessionId)))
        {
            if (!clicksBySession.TryGetValue(purchase.SessionId!, out var sessionClicks) || sessionClicks.Count == 0)
                continue;

            var lastClick = sessionClicks
                .Where(c => c.OccurredAtUtc <= purchase.OccurredAtUtc)
                .OrderByDescending(c => c.OccurredAtUtc)
                .FirstOrDefault() ?? sessionClicks[^1];

            var orderRevenue = purchase.Value ?? 0m;
            if (!string.IsNullOrWhiteSpace(purchase.EntityId) &&
                enrichment.OrdersForDay.TryGetValue(purchase.EntityId.Trim(), out var realOrder) &&
                realOrder.TotalRevenue > 0)
            {
                orderRevenue = realOrder.TotalRevenue;
            }

            var key = (lastClick.BannerId, lastClick.Placement, lastClick.DeviceType);
            attributedByBanner.TryGetValue(key, out var cur);
            attributedByBanner[key] = (cur.Orders + 1, cur.Revenue + orderRevenue);
        }

        return dayEvents
            .Where(e => e.EventType is "banner_impression" or "banner_click" && !string.IsNullOrWhiteSpace(e.EntityId))
            .GroupBy(e => (
                BannerId: Truncate(e.EntityId!.Trim(), 100),
                Placement: NormalizeDim(ExtractJsonString(e.MetadataJson, "placement", "slot", "position"), "unknown", 100),
                DeviceType: NormalizeDim(e.DeviceType, "unknown", 20)))
            .Select(g =>
            {
                enrichment.Banners.TryGetValue(g.Key.BannerId, out var dbBannerName);
                var metaTitle = g.Select(x => ExtractJsonString(x.MetadataJson, "title", "bannerName"))
                    .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
                attributedByBanner.TryGetValue(g.Key, out var attributed);

                return new DailyBannerMetric
                {
                    MetricDateUtc = dayStart,
                    BannerId = g.Key.BannerId,
                    BannerName = TruncateNullable(dbBannerName ?? metaTitle, 300),
                    Placement = g.Key.Placement,
                    DeviceType = g.Key.DeviceType,
                    Impressions = g.Count(x => x.EventType == "banner_impression"),
                    Clicks = g.Count(x => x.EventType == "banner_click"),
                    AttributedOrders = attributed.Orders,
                    AttributedRevenue = attributed.Revenue,
                    UniqueSessions = CountDistinctSessions(g.Select(x => x.SessionId)),
                    UpdatedAtUtc = now
                };
            })
            .ToList();
    }

    private static List<DailyWebVital> BuildWebVitalMetrics(
        IReadOnlyList<RawEventRow> dayEvents,
        DateTime dayStart,
        DateTime now)
    {
        var samples = new List<(string MetricName, string RouteGroup, string DeviceType, double NumericValue, string? ClientRating)>();

        foreach (var e in dayEvents)
        {
            if (e.EventType is not ("web_vital" or "web_vitals"))
                continue;

            var routeGroup = NormalizeRouteGroup(e.Path, e.MetadataJson);
            var deviceType = NormalizeDim(e.DeviceType, "unknown", 20);
            var rating = ExtractJsonString(e.MetadataJson, "rating");

            // P1 fix: Expand bundled { lcpMs, ttfbMs, cls, inpMs, fcpMs } metadata emitted by ActivityTrackerBootstrap.tsx
            var extractedBundled = false;
            if (!string.IsNullOrWhiteSpace(e.MetadataJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(e.MetadataJson);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var (metaKey, metricName) in BundledWebVitalKeys)
                        {
                            if (TryReadNonNegativeDouble(root, metaKey, out var val))
                            {
                                samples.Add((metricName, routeGroup, deviceType, val, rating));
                                extractedBundled = true;
                            }
                        }
                    }
                }
                catch (JsonException)
                {
                    // Fall through to single-metric parsing
                }
            }

            if (!extractedBundled && e.Value.HasValue && e.Value.Value >= 0m)
            {
                var singleName = NormalizeWebVitalName(e.EntityId, e.MetadataJson);
                if (!string.IsNullOrWhiteSpace(singleName))
                {
                    samples.Add((singleName, routeGroup, deviceType, (double)e.Value.Value, rating));
                }
            }
        }

        return samples
            .GroupBy(x => (x.MetricName, x.RouteGroup, x.DeviceType))
            .Select(g =>
            {
                var sorted = g.Select(x => x.NumericValue).OrderBy(v => v).ToList();
                var ratings = g.Select(x => ClassifyWebVitalRating(g.Key.MetricName, x.NumericValue, x.ClientRating)).ToList();

                return new DailyWebVital
                {
                    MetricDateUtc = dayStart,
                    MetricName = g.Key.MetricName,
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
    }

    private static (
        List<DailyCheckoutStepMetric> StepRows,
        List<DailyCheckoutFrictionMetric> FrictionRows,
        Dictionary<(string DeviceType, string UtmSource), Dictionary<int, HashSet<string>>> FunnelStepSessions,
        Dictionary<(string DeviceType, string UtmSource), int> FunnelFrictionCounts)
        BuildCheckoutRollups(IReadOnlyList<RawEventRow> dayEvents, DateTime dayStart, DateTime now)
    {
        var funnelStepSessions = new Dictionary<(string DeviceType, string UtmSource), Dictionary<int, HashSet<string>>>();
        var funnelFrictionCounts = new Dictionary<(string DeviceType, string UtmSource), int>();

        var stepBuckets = new Dictionary<(int Step, string DeviceType), (string StepName, HashSet<string> Sessions, int Count, decimal ValueSum)>();
        var frictionBuckets = new Dictionary<(int Step, string InvalidField, string DeviceType), (string StepLabel, HashSet<string> Sessions, int Count, string? TopReason)>();

        foreach (var e in dayEvents)
        {
            var dev = NormalizeDim(e.DeviceType, "unknown", 20);
            var utmSource = NormalizeDim(e.UtmSource, "(direct)");
            var funnelKey = (dev, utmSource);

            if (e.EventType == "checkout_step")
            {
                var stepNum = ExtractCheckoutStep(e.MetadataJson, e.EntityId) ?? 1;
                var stepName = ExtractJsonString(e.MetadataJson, "stepName")
                    ?? (DefaultCheckoutStepLabels.TryGetValue(stepNum, out var defLabel) ? defLabel : $"مرحله {stepNum}");

                if (!stepBuckets.TryGetValue((stepNum, dev), out var cur))
                {
                    cur = (Truncate(stepName, 100), new HashSet<string>(StringComparer.Ordinal), 0, 0m);
                }

                cur.Count++;
                cur.ValueSum += e.Value ?? 0m;
                if (!string.IsNullOrWhiteSpace(e.SessionId))
                    cur.Sessions.Add(e.SessionId!);
                stepBuckets[(stepNum, dev)] = cur;

                if (!funnelStepSessions.TryGetValue(funnelKey, out var stepMap))
                {
                    stepMap = new Dictionary<int, HashSet<string>>();
                    funnelStepSessions[funnelKey] = stepMap;
                }
                if (!stepMap.TryGetValue(stepNum, out var fSet))
                {
                    fSet = new HashSet<string>(StringComparer.Ordinal);
                    stepMap[stepNum] = fSet;
                }
                if (!string.IsNullOrWhiteSpace(e.SessionId))
                    fSet.Add(e.SessionId!);
            }
            else if (e.EventType == "checkout_friction")
            {
                var stepNum = ExtractCheckoutStep(e.MetadataJson, e.EntityId) ?? 1;
                var stage = ExtractJsonString(e.MetadataJson, "stage");
                var invalidField = Truncate(
                    ExtractJsonString(e.MetadataJson, "invalidField", "field") ?? stage ?? "unknown",
                    100);
                var stepLabel = Truncate(
                    ExtractJsonString(e.MetadataJson, "stepName")
                    ?? (DefaultCheckoutStepLabels.TryGetValue(stepNum, out var defLabel) ? defLabel : $"گام {stepNum}"),
                    100);
                var reason = ExtractJsonString(e.MetadataJson, "reason", "error")
                    ?? (stage == "submit" ? "خطای ثبت نهایی سفارش"
                        : stage == "validation" ? "خطای اعتبارسنجی فرم تسویه"
                        : stage);

                if (!frictionBuckets.TryGetValue((stepNum, invalidField, dev), out var cur))
                {
                    cur = (stepLabel, new HashSet<string>(StringComparer.Ordinal), 0, TruncateNullable(reason, 200));
                }

                cur.Count++;
                if (string.IsNullOrWhiteSpace(cur.TopReason) && !string.IsNullOrWhiteSpace(reason))
                    cur.TopReason = TruncateNullable(reason, 200);
                if (!string.IsNullOrWhiteSpace(e.SessionId))
                    cur.Sessions.Add(e.SessionId!);
                frictionBuckets[(stepNum, invalidField, dev)] = cur;

                funnelFrictionCounts.TryGetValue(funnelKey, out var fc);
                funnelFrictionCounts[funnelKey] = fc + 1;
            }
        }

        var stepRows = stepBuckets.Select(kvp => new DailyCheckoutStepMetric
        {
            MetricDateUtc = dayStart,
            Step = kvp.Key.Step,
            StepName = kvp.Value.StepName,
            DeviceType = kvp.Key.DeviceType,
            DistinctSessions = kvp.Value.Sessions.Count,
            EventCount = kvp.Value.Count,
            TotalValue = kvp.Value.ValueSum,
            UpdatedAtUtc = now
        }).ToList();

        var frictionRows = frictionBuckets.Select(kvp => new DailyCheckoutFrictionMetric
        {
            MetricDateUtc = dayStart,
            Step = kvp.Key.Step,
            StepLabel = kvp.Value.StepLabel,
            InvalidField = kvp.Key.InvalidField,
            DeviceType = kvp.Key.DeviceType,
            ErrorCount = kvp.Value.Count,
            AffectedSessions = Math.Max(kvp.Value.Sessions.Count, kvp.Value.Sessions.Count == 0 ? kvp.Value.Count : 0),
            TopReason = kvp.Value.TopReason,
            UpdatedAtUtc = now
        }).ToList();

        return (stepRows, frictionRows, funnelStepSessions, funnelFrictionCounts);
    }

    private static List<DailyUserMetric> BuildUserMetrics(
        IReadOnlyList<RawEventRow> dayEvents,
        DateTime dayStart,
        DateTime now,
        IReadOnlyDictionary<string, string> anonToUserMap)
    {
        var grouped = new Dictionary<string, (
            string? UserId,
            string? AnonymousId,
            bool IsAnonymous,
            List<RawEventRow> Events)>(StringComparer.Ordinal);

        foreach (var e in dayEvents)
        {
            var rawUserId = string.IsNullOrWhiteSpace(e.UserId) ? null : e.UserId.Trim();
            var rawAnonId = string.IsNullOrWhiteSpace(e.AnonymousId) ? null : e.AnonymousId.Trim();
            var rawSessionId = string.IsNullOrWhiteSpace(e.SessionId) ? null : e.SessionId.Trim();

            var resolvedUserId = rawUserId
                ?? (rawAnonId != null && anonToUserMap.TryGetValue(rawAnonId, out var linkedUid) ? linkedUid : null);

            var isAnonymous = string.IsNullOrWhiteSpace(resolvedUserId);
            var visitorKey = !isAnonymous
                ? $"u:{resolvedUserId}"
                : rawAnonId != null
                    ? $"a:{rawAnonId}"
                    : rawSessionId != null
                        ? $"s:{rawSessionId}"
                        : null;

            if (visitorKey == null)
                continue;

            if (!grouped.TryGetValue(visitorKey, out var bucket))
            {
                bucket = (resolvedUserId, rawAnonId, isAnonymous, new List<RawEventRow>());
                grouped[visitorKey] = bucket;
            }
            else if (string.IsNullOrWhiteSpace(bucket.AnonymousId) && rawAnonId != null)
            {
                grouped[visitorKey] = (bucket.UserId, rawAnonId, bucket.IsAnonymous, bucket.Events);
            }

            bucket.Events.Add(e);
        }

        var rows = new List<DailyUserMetric>(grouped.Count);

        foreach (var (visitorKey, bucket) in grouped)
        {
            var sessions = new HashSet<string>(StringComparer.Ordinal);
            var deviceCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var impressions = 0;
            var views = 0;
            var carts = 0;
            var checkoutStarts = 0;
            var purchases = 0;
            var revenue = 0m;
            var zeroSearches = 0;
            var frictions = 0;
            var promos = 0;
            string? lastUtmSource = null;
            string? lastUtmCampaign = null;
            var lastActive = DateTime.MinValue;
            var lcpSum = 0d;
            var lcpCount = 0;

            foreach (var ev in bucket.Events.OrderByDescending(x => x.OccurredAtUtc))
            {
                if (!string.IsNullOrWhiteSpace(ev.SessionId))
                    sessions.Add(ev.SessionId!);

                var dev = NormalizeDim(ev.DeviceType, "unknown", 20);
                if (dev != "unknown")
                {
                    deviceCounts.TryGetValue(dev, out var cnt);
                    deviceCounts[dev] = cnt + 1;
                }

                if (ev.OccurredAtUtc > lastActive)
                    lastActive = ev.OccurredAtUtc;

                if (lastUtmSource == null && !string.IsNullOrWhiteSpace(ev.UtmSource))
                    lastUtmSource = Truncate(ev.UtmSource.Trim(), 100);
                if (lastUtmCampaign == null && !string.IsNullOrWhiteSpace(ev.UtmCampaign))
                    lastUtmCampaign = Truncate(ev.UtmCampaign.Trim(), 150);

                switch (ev.EventType)
                {
                    case "product_impression":
                        impressions++;
                        break;
                    case "product_view":
                        views++;
                        break;
                    case "add_to_cart":
                        carts++;
                        break;
                    case "checkout_step":
                        checkoutStarts++;
                        break;
                    case "checkout_friction":
                        frictions++;
                        break;
                    case "purchase":
                        purchases++;
                        revenue += ev.Value ?? 0m;
                        break;
                    case "search_performed":
                    case "search":
                        if (IsZeroResultSearch(ev.MetadataJson, ev.Quantity))
                            zeroSearches++;
                        break;
                    case "promo_code_attempt":
                        promos++;
                        break;
                    case "web_vital":
                    case "web_vitals":
                        if (TryExtractLcpMs(ev, out var lcpMs))
                        {
                            lcpSum += lcpMs;
                            lcpCount++;
                        }
                        break;
                }
            }

            var primaryDevice = deviceCounts
                .OrderByDescending(kv => kv.Value)
                .Select(kv => kv.Key)
                .FirstOrDefault() ?? "unknown";

            rows.Add(new DailyUserMetric
            {
                MetricDateUtc = dayStart,
                VisitorKey = Truncate(visitorKey, 160),
                UserId = TruncateNullable(bucket.UserId, 150),
                AnonymousId = TruncateNullable(bucket.AnonymousId, 100),
                IsAnonymous = bucket.IsAnonymous,
                SessionCount = sessions.Count > 0 ? sessions.Count : 1,
                TotalEvents = bucket.Events.Count,
                ProductImpressions = impressions,
                ProductViews = views,
                AddToCartCount = carts,
                CheckoutStartCount = checkoutStarts,
                PurchaseCount = purchases,
                TotalRevenue = revenue,
                ZeroResultSearches = zeroSearches,
                CheckoutFrictionCount = frictions,
                PromoAttempts = promos,
                PrimaryDevice = primaryDevice,
                LastUtmSource = lastUtmSource,
                LastUtmCampaign = lastUtmCampaign,
                LastActiveAtUtc = lastActive == DateTime.MinValue ? dayStart : lastActive,
                LcpSumMs = lcpSum,
                LcpSampleCount = lcpCount,
                UpdatedAtUtc = now
            });
        }

        return rows;
    }

    private static List<DailyFilterGapMetric> BuildFilterGapMetrics(
        IReadOnlyList<RawEventRow> dayEvents,
        DateTime dayStart,
        DateTime now)
    {
        var buckets = new Dictionary<(string CategorySlug, string Brands, string AttrKeys), (
            string FilterSignature,
            int FilterCount,
            int ZeroResultCount,
            HashSet<string> Sessions,
            DateTime LastSeenAtUtc)>();

        foreach (var e in dayEvents)
        {
            if (e.EventType != "filter_applied")
                continue;

            var categorySlug = NormalizeDim(
                ExtractJsonString(e.MetadataJson, "categorySlug", "category") ?? e.EntityId,
                "unknown",
                150);
            var brands = Truncate(ExtractJsonString(e.MetadataJson, "brands") ?? string.Empty, 300);
            var attrKeys = Truncate(ExtractJsonString(e.MetadataJson, "attrKeys", "attributes") ?? string.Empty, 300);
            var isZeroResult = IsZeroResultSearch(e.MetadataJson, e.Quantity);
            var signature = Truncate(BuildFilterSignature(e.MetadataJson, brands, attrKeys), 500);

            var key = (categorySlug, brands, attrKeys);
            if (!buckets.TryGetValue(key, out var cur))
            {
                cur = (signature, 0, 0, new HashSet<string>(StringComparer.Ordinal), e.OccurredAtUtc);
            }

            cur.FilterCount++;
            if (isZeroResult)
                cur.ZeroResultCount++;
            if (!string.IsNullOrWhiteSpace(e.SessionId))
                cur.Sessions.Add(e.SessionId!);
            if (e.OccurredAtUtc > cur.LastSeenAtUtc)
                cur.LastSeenAtUtc = e.OccurredAtUtc;

            buckets[key] = cur;
        }

        return buckets.Select(kvp => new DailyFilterGapMetric
        {
            MetricDateUtc = dayStart,
            CategorySlug = kvp.Key.CategorySlug,
            Brands = kvp.Key.Brands,
            AttrKeys = kvp.Key.AttrKeys,
            FilterSignature = string.IsNullOrWhiteSpace(kvp.Value.FilterSignature) ? "فیلتر ترکیبی" : kvp.Value.FilterSignature,
            FilterCount = kvp.Value.FilterCount,
            ZeroResultCount = kvp.Value.ZeroResultCount,
            UniqueSessions = kvp.Value.Sessions.Count,
            LastSeenAtUtc = kvp.Value.LastSeenAtUtc,
            UpdatedAtUtc = now
        }).ToList();
    }

    private static List<DailyPricingStrategyMetric> BuildPricingStrategyMetrics(
        IReadOnlyList<RawEventRow> dayEvents,
        DateTime dayStart,
        DateTime now,
        TransactionalEnrichment enrichment,
        PurchaseAttributionResult purchaseAttribution)
    {
        var map = new Dictionary<string, (int Views, int AddToCart, int Purchases, decimal Revenue)>(StringComparer.OrdinalIgnoreCase);

        void Add(string strategy, int views, int carts)
        {
            var key = ProductPricingCalculator.NormalizeStrategy(strategy);
            map.TryGetValue(key, out var cur);
            map[key] = (cur.Views + views, cur.AddToCart + carts, cur.Purchases, cur.Revenue);
        }

        foreach (var e in dayEvents)
        {
            if (e.EventType is not ("product_view" or "add_to_cart"))
                continue;

            var metaStrategy = ExtractJsonString(e.MetadataJson, "pricingStrategy");
            string? resolved = metaStrategy;
            if (string.IsNullOrWhiteSpace(resolved) &&
                !string.IsNullOrWhiteSpace(e.EntityId) &&
                enrichment.Products.TryGetValue(e.EntityId.Trim(), out var prodSnap))
            {
                resolved = prodSnap.PricingStrategy;
            }

            if (string.IsNullOrWhiteSpace(resolved))
                continue;

            if (e.EventType == "product_view")
                Add(resolved, 1, 0);
            else
                Add(resolved, 0, 1);
        }

        foreach (var (strategy, purchaseData) in purchaseAttribution.ByStrategy)
        {
            if (string.Equals(strategy, "unknown", StringComparison.OrdinalIgnoreCase))
                continue;

            map.TryGetValue(strategy, out var cur);
            var count = purchaseData.DistinctOrders.Count + purchaseData.DirectEvents;
            map[strategy] = (cur.Views, cur.AddToCart, cur.Purchases + count, cur.Revenue + purchaseData.Revenue);
        }

        return map.Select(kvp => new DailyPricingStrategyMetric
        {
            MetricDateUtc = dayStart,
            PricingStrategy = Truncate(kvp.Key, 30),
            Views = kvp.Value.Views,
            AddToCartCount = kvp.Value.AddToCart,
            PurchaseCount = kvp.Value.Purchases,
            PurchaseRevenue = kvp.Value.Revenue,
            UpdatedAtUtc = now
        }).ToList();
    }

    private static List<DailyPromoMetric> BuildPromoMetrics(
        IReadOnlyList<RawEventRow> dayEvents,
        DateTime dayStart,
        DateTime now)
    {
        var map = new Dictionary<string, (int Attempts, int Success, int Fail, string? FailReason, decimal Revenue)>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in dayEvents)
        {
            if (e.EventType != "promo_code_attempt")
                continue;

            var explicitCode = ExtractJsonString(e.MetadataJson, "code", "promoCode");
            var codeLen = ExtractJsonInt(e.MetadataJson, "codeLength");
            var code = Truncate(
                !string.IsNullOrWhiteSpace(explicitCode)
                    ? explicitCode!.ToUpperInvariant()
                    : codeLen is > 0
                        ? $"کد ({codeLen} کاراکتر)"
                        : "کد ثبت‌شده",
                100);

            var applied = ExtractJsonBool(e.MetadataJson, "applied", "success") ?? true;
            var failReason = ExtractJsonString(e.MetadataJson, "failReason", "reason", "error");

            map.TryGetValue(code, out var cur);
            cur.Attempts++;
            if (applied)
            {
                cur.Success++;
                cur.Revenue += e.Value ?? 0m;
            }
            else
            {
                cur.Fail++;
                if (string.IsNullOrWhiteSpace(cur.FailReason) && !string.IsNullOrWhiteSpace(failReason))
                    cur.FailReason = TruncateNullable(failReason, 200);
            }
            map[code] = cur;
        }

        return map.Select(kvp => new DailyPromoMetric
        {
            MetricDateUtc = dayStart,
            Code = kvp.Key,
            Attempts = kvp.Value.Attempts,
            SuccessCount = kvp.Value.Success,
            FailCount = kvp.Value.Fail,
            TopFailReason = kvp.Value.FailReason,
            AttributedRevenue = kvp.Value.Revenue,
            UpdatedAtUtc = now
        }).ToList();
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

    private static string? TruncateNullable(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string? NormalizeCoverThumbnail(string? imageUrl, IImageHelper? imageHelper)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return null;

        if (imageHelper != null)
        {
            var normalized = imageHelper.NormalizeMediaPath(imageUrl);
            if (!string.IsNullOrWhiteSpace(normalized))
                return imageHelper.GetThumbnailUrl(normalized) ?? normalized;
        }

        var clean = imageUrl.Trim().Replace('\\', '/').TrimStart('/');
        if (clean.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;

        if (clean.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) &&
            !clean.EndsWith("_thumb.webp", StringComparison.OrdinalIgnoreCase))
        {
            return clean[..^5] + "_thumb.webp";
        }

        return clean;
    }

    private static bool TryExtractLcpMs(RawEventRow ev, out double lcpMs)
    {
        lcpMs = 0;
        if (!string.IsNullOrWhiteSpace(ev.MetadataJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(ev.MetadataJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    TryReadNonNegativeDouble(doc.RootElement, "lcpMs", out var metaLcp) &&
                    metaLcp > 0)
                {
                    lcpMs = metaLcp;
                    return true;
                }
            }
            catch (JsonException) { }
        }

        if (string.Equals(ev.EntityId?.Trim(), "LCP", StringComparison.OrdinalIgnoreCase) &&
            ev.Value.HasValue && ev.Value.Value > 0m)
        {
            lcpMs = (double)ev.Value.Value;
            return true;
        }

        return false;
    }

    private static bool TryReadNonNegativeDouble(JsonElement root, string propName, out double value)
    {
        value = 0;
        if (!root.TryGetProperty(propName, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var d) &&
            !double.IsNaN(d) && !double.IsInfinity(d) && d >= 0d)
        {
            value = d;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            double.TryParse(prop.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var parsed) &&
            !double.IsNaN(parsed) && !double.IsInfinity(parsed) && parsed >= 0d)
        {
            value = parsed;
            return true;
        }

        return false;
    }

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

    private static List<string> ExtractProductIdsFromMetadata(string? metadataJson)
    {
        var ids = new List<string>();
        if (string.IsNullOrWhiteSpace(metadataJson))
            return ids;

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return ids;

            if (root.TryGetProperty("productIds", out var prop) && prop.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in prop.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var n))
                        ids.Add(n.ToString());
                    else if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                        ids.Add(el.GetString()!.Trim());
                }
            }
        }
        catch (JsonException) { }

        return ids;
    }

    private static int? ExtractCheckoutStep(string? metadataJson, string? entityId)
    {
        var fromMeta = ExtractJsonInt(metadataJson, "step");
        if (fromMeta.HasValue)
            return fromMeta.Value;

        if (!string.IsNullOrWhiteSpace(entityId) && int.TryParse(entityId.Trim(), out var parsed))
            return parsed;

        return null;
    }

    private static string BuildFilterSignature(string? metadataJson, string brands, string attrKeys)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(brands)) parts.Add($"برند: {brands}");
        if (!string.IsNullOrWhiteSpace(attrKeys)) parts.Add($"ویژگی‌ها: {attrKeys}");
        if (ExtractJsonBool(metadataJson, "inStock") == true) parts.Add("فقط موجود");
        if (ExtractJsonBool(metadataJson, "discounted") == true) parts.Add("تخفیف‌دار");
        if (ExtractJsonBool(metadataJson, "express") == true) parts.Add("ارسال فوری");
        var sort = ExtractJsonString(metadataJson, "sort");
        if (!string.IsNullOrWhiteSpace(sort)) parts.Add($"مرتب‌سازی: {sort}");
        return string.Join(" • ", parts);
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
                if (root.TryGetProperty(key, out var prop))
                {
                    if (prop.ValueKind == JsonValueKind.String)
                    {
                        var val = prop.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val))
                            return val;
                    }
                    else if (prop.ValueKind == JsonValueKind.Number)
                    {
                        return prop.GetRawText();
                    }
                }
            }
        }
        catch (JsonException) { }

        return null;
    }

    private static int? ExtractJsonInt(string? metadataJson, string key)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(key, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var n))
                    return n;
                if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out var p))
                    return p;
            }
        }
        catch (JsonException) { }

        return null;
    }

    private static bool? ExtractJsonBool(string? metadataJson, params string[] candidateKeys)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(metadataJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            foreach (var key in candidateKeys)
            {
                if (!doc.RootElement.TryGetProperty(key, out var prop))
                    continue;

                if (prop.ValueKind == JsonValueKind.True) return true;
                if (prop.ValueKind == JsonValueKind.False) return false;
                if (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out var b))
                    return b;
            }
        }
        catch (JsonException) { }

        return null;
    }

    private static bool IsZeroResultSearch(string? metadataJson, int? quantity = null)
    {
        if (!string.IsNullOrWhiteSpace(metadataJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(metadataJson);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (TryReadBool(root, "isZeroResult", out var izr) && izr)
                        return true;

                    if (TryReadBool(root, "zeroResults", out var zr) && zr)
                        return true;

                    if (root.TryGetProperty("resultCount", out var rc) && rc.TryGetInt32(out var count))
                        return count == 0;

                    if (root.TryGetProperty("resultsCount", out var rsc) && rsc.TryGetInt32(out var count2))
                        return count2 == 0;
                }
            }
            catch (JsonException) { }
        }

        return quantity == 0;
    }

    private static bool TryReadBool(JsonElement root, string key, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(key, out var prop))
            return false;

        if (prop.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }
        if (prop.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }
        if (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out var parsed))
        {
            value = parsed;
            return true;
        }

        return false;
    }
}
