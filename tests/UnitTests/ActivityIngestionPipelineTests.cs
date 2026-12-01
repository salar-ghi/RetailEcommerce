using System.Text.Json;
using Application.Common;
using Application.DTOs;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace UnitTests;

public class ActivityIngestionPipelineTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _appDbContext;
    private readonly TestActivityDbContextFactory _activityDbFactory;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;

    private sealed class SqliteAppDbContext : AppDbContext
    {
        public SqliteAppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            AdaptForSqlite(modelBuilder);
        }
    }

    private sealed class TestActivityDbContextFactory : IDbContextFactory<ActivityDbContext>
    {
        private readonly DbContextOptions<ActivityDbContext> _options;

        public TestActivityDbContextFactory(SqliteConnection connection)
        {
            _options = new DbContextOptionsBuilder<ActivityDbContext>()
                .UseSqlite(connection)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .Options;
        }

        public ActivityDbContext CreateDbContext() => new SqliteActivityDbContext(_options);
    }

    private sealed class SqliteActivityDbContext : ActivityDbContext
    {
        public SqliteActivityDbContext(DbContextOptions<ActivityDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            AdaptForSqlite(modelBuilder);
        }
    }

    private static void AdaptForSqlite(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                var colType = property.GetColumnType();
                if (!string.IsNullOrEmpty(colType) && colType.Contains("max", StringComparison.OrdinalIgnoreCase))
                {
                    property.SetColumnType(property.ClrType == typeof(byte[]) ? "BLOB" : "TEXT");
                }

                if (property.IsConcurrencyToken && property.ClrType == typeof(byte[]))
                {
                    property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
                    property.SetDefaultValueSql("X'01'");
                }
            }
        }
    }

    public ActivityIngestionPipelineTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var appOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        _appDbContext = new SqliteAppDbContext(appOptions);
        _appDbContext.Database.EnsureCreated();

        _activityDbFactory = new TestActivityDbContextFactory(_connection);

        var mockCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_appDbContext, mockCache.Object);

        var config = new TypeAdapterConfig();
        new UserActivityMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);
    }

    [Fact]
    public void EnqueueBatch_EnforcesJwtUserIdOverride_ClampsClockDrift_HashesIpDaily_AndFiltersWhitelist()
    {
        // Arrange
        var queue = new ActivityIngestionQueue(capacity: 100);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ActivityTracking:IpHashSalt"] = "test-secret-salt" })
            .Build();
        var service = new UserActivityService(_unitOfWork, _mapper, queue, config);

        var receivedDay1 = new DateTime(2026, 12, 1, 14, 0, 0, DateTimeKind.Utc);
        var request = new ActivityBatchRequest
        {
            SessionId = "sess-1",
            AnonymousId = "anon-1",
            UserId = "42", // Spoofed by guest — MUST be ignored when unauthenticated!
            Context = new ActivitySessionContextDto
            {
                DeviceType = "mobile",
                Viewport = "390x844",
                UtmSource = "instagram",
                UtmCampaign = "winter_sale"
            },
            Events = new List<ActivityEventDto>
            {
                new()
                {
                    EventId = "11111111-1111-1111-1111-111111111111",
                    EventType = "product_view",
                    OccurredAt = receivedDay1.AddHours(72), // Drifted > 24h -> must clamp to ReceivedAtUtc
                    Path = "/product/12",
                    EntityType = "product",
                    EntityId = "12",
                    Value = 450000m,
                    Quantity = 1,
                    Metadata = new Dictionary<string, JsonElement>
                    {
                        ["inStock"] = JsonDocument.Parse("true").RootElement.Clone()
                    }
                },
                new()
                {
                    EventId = "22222222-2222-2222-2222-222222222222",
                    EventType = "not_in_whitelist_event",
                    Path = "/evil"
                }
            }
        };

        // Act 1: Unauthenticated guest request
        var guestResult = service.EnqueueBatch(
            request,
            new ActivityRequestContext(
                AuthenticatedUserId: null,
                RemoteIpAddress: "203.0.113.10",
                UserAgent: "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/125.0.0.0 Mobile Safari/537.36",
                ReceivedAtUtc: receivedDay1));

        // Assert 1
        Assert.Equal(1, guestResult.Accepted);
        Assert.Equal(1, guestResult.Rejected);
        Assert.Equal(0, guestResult.Dropped);

        Assert.True(queue.Reader.TryRead(out var guestRecord));
        Assert.Null(guestRecord.UserId); // Spoofed client userId stripped!
        Assert.Equal("anon-1", guestRecord.AnonymousId);
        Assert.Equal("product_view", guestRecord.EventType);
        Assert.Equal(receivedDay1, guestRecord.OccurredAtUtc); // Clamped from +72h drift
        Assert.Equal("Chrome / Android", guestRecord.UserAgentFamily);
        Assert.Equal("instagram", guestRecord.UtmSource);
        Assert.Equal("winter_sale", guestRecord.UtmCampaign);
        Assert.NotNull(guestRecord.IpHash);
        Assert.Equal(64, guestRecord.IpHash!.Length);
        Assert.DoesNotContain("203.0.113.10", guestRecord.IpHash);

        // Same IP on next UTC day rotates to a different hash
        var nextDayHash = ActivityEventNormalizer.ComputeDailyIpHash("203.0.113.10", receivedDay1.AddDays(1), "test-secret-salt");
        Assert.NotEqual(guestRecord.IpHash, nextDayHash);

        // Act 2: Authenticated user (JWT claim "99" overrides client-sent "42")
        var authResult = service.EnqueueBatch(
            request,
            new ActivityRequestContext(
                AuthenticatedUserId: "99",
                RemoteIpAddress: "203.0.113.10",
                UserAgent: "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 Safari/604.1",
                ReceivedAtUtc: receivedDay1));

        Assert.Equal(1, authResult.Accepted);
        Assert.True(queue.Reader.TryRead(out var authRecord));
        Assert.Equal("99", authRecord.UserId);
        Assert.Equal("Safari / iOS", authRecord.UserAgentFamily);
    }

    [Fact]
    public void BoundedQueue_ShedsLowPriorityImpressionsAbove80Percent_WhilePreservingCriticalEvents()
    {
        // Arrange: capacity 10 -> 80% threshold = 8 items
        var queue = new ActivityIngestionQueue(capacity: 10);
        var now = DateTime.UtcNow;

        ActivityRecord MakeRecord(string eventType, ActivityEventPriority priority) => new(
            EventId: Guid.NewGuid().ToString("D"),
            EventType: eventType,
            Platform: "bazaar-azad",
            UserId: null,
            AnonymousId: "anon-q",
            SessionId: "sess-q",
            EntityType: "product",
            EntityId: "1",
            DeviceType: "mobile",
            Value: null,
            Quantity: null,
            Path: "/",
            UtmSource: null,
            UtmMedium: null,
            UtmCampaign: null,
            UtmContent: null,
            UtmTerm: null,
            Viewport: null,
            Referrer: null,
            IpHash: null,
            UserAgentFamily: "Chrome / Android",
            OccurredAtUtc: now,
            ReceivedAtUtc: now,
            MetadataJson: null,
            Priority: priority,
            IsIdentityStitch: false);

        // Fill queue to 80% with normal events
        for (var i = 0; i < 8; i++)
        {
            Assert.True(queue.TryEnqueue(MakeRecord("page_view", ActivityEventPriority.Normal)));
        }

        // Act: low-priority impressions must be shed at >= 80% fill
        Assert.False(queue.TryEnqueue(MakeRecord("product_impression", ActivityEventPriority.Low)));
        Assert.False(queue.TryEnqueue(MakeRecord("banner_impression", ActivityEventPriority.Low)));
        Assert.Equal(2, queue.ShedLowPriorityTotal);
        Assert.Equal(2, queue.DroppedTotal);

        // Critical conversion events MUST still be accepted in the remaining 20% headroom!
        Assert.True(queue.TryEnqueue(MakeRecord("add_to_cart", ActivityEventPriority.Critical)));
        Assert.True(queue.TryEnqueue(MakeRecord("purchase", ActivityEventPriority.Critical)));
        Assert.Equal(10, queue.ApproximateCount);
        Assert.Equal(10, queue.EnqueuedTotal);
    }

    [Fact]
    public async Task IngestionWorkerAndBatchWriter_DeduplicatesEventIds_AndStitchesAnonymousToUserAtReadTime()
    {
        // Arrange
        var queue = new ActivityIngestionQueue(capacity: 1000);
        var service = new UserActivityService(_unitOfWork, _mapper, queue);
        var writer = new ActivityBatchWriter(_activityDbFactory, NullLogger<ActivityBatchWriter>.Instance);
        var workerConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ActivityTracking:BatchSize"] = "200",
                ["ActivityTracking:FlushIntervalMs"] = "150"
            })
            .Build();
        var worker = new ActivityIngestionWorker(queue, writer, NullLogger<ActivityIngestionWorker>.Instance, workerConfig);

        var now = DateTime.UtcNow;
        var purchaseEventId = Guid.NewGuid().ToString("D");

        // Start real BackgroundService worker
        await worker.StartAsync(CancellationToken.None);

        try
        {
            // Step 1: Anonymous guest browses and purchases (with duplicate retry inside same batch!)
            service.EnqueueBatch(
                new ActivityBatchRequest
                {
                    SessionId = "sess-stitch-1",
                    AnonymousId = "anon-stitch-1",
                    Context = new ActivitySessionContextDto { DeviceType = "mobile", UtmSource = "instagram" },
                    Events = new List<ActivityEventDto>
                    {
                        new() { EventId = Guid.NewGuid().ToString("D"), EventType = "product_view", OccurredAt = now.AddMinutes(-5), EntityType = "product", EntityId = "12", Path = "/product/12" },
                        new() { EventId = purchaseEventId, EventType = "purchase", OccurredAt = now.AddMinutes(-2), EntityType = "product", EntityId = "12", Value = 450000m, Quantity = 1, Path = "/order-complete" },
                        new() { EventId = purchaseEventId, EventType = "purchase", OccurredAt = now.AddMinutes(-2), EntityType = "product", EntityId = "12", Value = 450000m, Quantity = 1, Path = "/order-complete" }
                    }
                },
                new ActivityRequestContext(null, "198.51.100.5", "Chrome/125", now));

            await WaitForFlushedAsync(queue, expectedMinimum: 2, TimeSpan.FromSeconds(5));

            // Step 2: Retry the EXACT same purchase EventId in a second batch + user logs in (user_identify)
            service.EnqueueBatch(
                new ActivityBatchRequest
                {
                    SessionId = "sess-stitch-1",
                    AnonymousId = "anon-stitch-1",
                    Context = new ActivitySessionContextDto { DeviceType = "mobile", UtmSource = "instagram" },
                    Events = new List<ActivityEventDto>
                    {
                        new() { EventId = purchaseEventId, EventType = "purchase", OccurredAt = now.AddMinutes(-2), EntityType = "product", EntityId = "12", Value = 450000m, Quantity = 1, Path = "/order-complete" },
                        new() { EventId = Guid.NewGuid().ToString("D"), EventType = "user_identify", OccurredAt = now.AddMinutes(-1), EntityType = "user", EntityId = "42", Path = "/auth/login" },
                        new() { EventId = Guid.NewGuid().ToString("D"), EventType = "page_view", OccurredAt = now, Path = "/user/orders" }
                    }
                },
                new ActivityRequestContext("42", "198.51.100.5", "Chrome/125", now));

            await WaitForFlushedAsync(queue, expectedMinimum: 4, TimeSpan.FromSeconds(5));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }

        // Assert: EventId idempotency — purchase was inserted ONCE across both duplicate retries!
        var persistedPurchases = await _appDbContext.UserActivities
            .Where(a => a.EventId == purchaseEventId)
            .ToListAsync();
        Assert.Single(persistedPurchases);
        Assert.Null(persistedPurchases[0].UserId); // Historical row was NOT locked/updated!

        // Assert: Identity stitch link stored in UserAnonymousLinks
        var link = await _appDbContext.UserAnonymousLinks.SingleAsync();
        Assert.Equal("anon-stitch-1", link.AnonymousId);
        Assert.Equal("42", link.UserId);

        // Assert: Querying by UserId WITH stitched anonymous history returns ALL 4 events (2 pre-login + 2 post-login)
        var stitchedHistory = await service.GetActivitiesAsync(new UserActivityFilterDto
        {
            UserId = "42",
            IncludeStitchedAnonymous = true,
            PageSize = 50
        });
        Assert.Equal(4, stitchedHistory.TotalCount);

        // Assert: Querying WITHOUT stitched anonymous returns only the 2 authenticated events
        var authOnlyHistory = await service.GetActivitiesAsync(new UserActivityFilterDto
        {
            UserId = "42",
            IncludeStitchedAnonymous = false,
            PageSize = 50
        });
        Assert.Equal(2, authOnlyHistory.TotalCount);
    }

    [Fact]
    public async Task CqrsRollupAndCachedReadService_AggregatesAllSummaryTables_CachesAndInvalidatesOnRollup_AndPurgesExpiredRawEvents()
    {
        // Arrange
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cacheConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ActivityTracking:AnalyticsCacheMinutes"] = "10",
                ["ActivityTracking:RollupIntervalMinutes"] = "30"
            })
            .Build();
        var analyticsCache = new ActivityAnalyticsCache(memoryCache, NullLogger<ActivityAnalyticsCache>.Instance, null, cacheConfig);
        Assert.Equal(TimeSpan.FromMinutes(10), analyticsCache.CacheDuration);

        var writer = new ActivityBatchWriter(_activityDbFactory, NullLogger<ActivityBatchWriter>.Instance);
        var rollupService = new ActivityRollupService(_activityDbFactory, NullLogger<ActivityRollupService>.Instance, analyticsCache);
        var readService = new ActivityAnalyticsReadService(_activityDbFactory, analyticsCache);
        var rollupWorker = new ActivityRollupWorker(rollupService, NullLogger<ActivityRollupWorker>.Instance, cacheConfig);
        Assert.Equal(TimeSpan.FromMinutes(30), rollupWorker.RollupInterval);

        var targetDay = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        var oldDay = DateTime.UtcNow.AddDays(-120);

        ActivityRecord Ev(
            string eventType,
            DateTime occurredAt,
            string sessionId,
            string? entityType = null,
            string? entityId = null,
            decimal? value = null,
            int? qty = null,
            string? utmSource = "instagram",
            string? utmCampaign = "black_friday",
            string? path = "/",
            string? metadataJson = null) => new(
                EventId: Guid.NewGuid().ToString("D"),
                EventType: eventType,
                Platform: "bazaar-azad",
                UserId: null,
                AnonymousId: $"anon-{sessionId}",
                SessionId: sessionId,
                EntityType: entityType,
                EntityId: entityId,
                DeviceType: "mobile",
                Value: value,
                Quantity: qty,
                Path: path,
                UtmSource: utmSource,
                UtmMedium: "cpc",
                UtmCampaign: utmCampaign,
                UtmContent: null,
                UtmTerm: null,
                Viewport: "390x844",
                Referrer: null,
                IpHash: "abc",
                UserAgentFamily: "Chrome / Android",
                OccurredAtUtc: occurredAt,
                ReceivedAtUtc: occurredAt,
                MetadataJson: metadataJson,
                Priority: ActivityEventNormalizer.ClassifyPriority(eventType),
                IsIdentityStitch: false);

        await writer.WriteBatchAsync(new[]
        {
            Ev("page_view", targetDay, "s1"),
            Ev("banner_impression", targetDay, "s1", "banner", "hero-1", metadataJson: "{\"placement\":\"home_hero\"}"),
            Ev("banner_impression", targetDay, "s2", "banner", "hero-1", metadataJson: "{\"placement\":\"home_hero\"}"),
            Ev("banner_click", targetDay, "s1", "banner", "hero-1", metadataJson: "{\"placement\":\"home_hero\"}"),
            Ev("product_impression", targetDay, "s1", "product", "12"),
            Ev("product_click", targetDay, "s1", "product", "12", metadataJson: "{\"source\":\"search\"}"),
            Ev("product_view", targetDay, "s1", "product", "12", 450000m, 1, path: "/product/12"),
            Ev("add_to_cart", targetDay, "s1", "product", "12", 450000m, 1, path: "/product/12"),
            Ev("checkout_step", targetDay, "s1", "checkout", "shipping", path: "/checkout"),
            Ev("purchase", targetDay, "s1", "product", "12", 900000m, 2, path: "/order-complete"),
            Ev("search_performed", targetDay, "s1", "search", "dior sauvage", metadataJson: "{\"resultCount\":5}"),
            Ev("search_performed", targetDay, "s2", "search", "dior sauvage", metadataJson: "{\"resultCount\":0}"),
            Ev("web_vital", targetDay, "s1", "web_vital", "LCP", 1800m, path: "/product/12"),
            Ev("web_vital", targetDay, "s2", "web_vital", "LCP", 3200m, path: "/product/12"),
            Ev("web_vital", targetDay, "s3", "web_vital", "LCP", 4600m, path: "/product/12"),
            // Expired event (> 90 days old)
            Ev("page_view", oldDay, "s-old")
        });

        // Act: Run rollup TWICE for targetDay to prove idempotency
        var firstRun = await rollupService.AggregateDateAsync(targetDay);
        var secondRun = await rollupService.AggregateDateAsync(targetDay);

        Assert.Equal(1, firstRun.FunnelMetricsUpserted);
        Assert.Equal(1, firstRun.ProductMetricsUpserted);
        Assert.Equal(1, firstRun.SearchMetricsUpserted);
        Assert.Equal(1, firstRun.BannerMetricsUpserted);
        Assert.Equal(1, firstRun.WebVitalsUpserted);
        Assert.Equal(1, secondRun.ProductMetricsUpserted);

        // Act: Read unified CQRS dashboard (hits summary tables ONLY + populates 10-min cache)
        var dashboard = await readService.GetDashboardAsync(targetDay, targetDay, top: 20);

        // Assert: DailyFunnelMetrics
        var fn = Assert.Single(dashboard.Funnel);
        Assert.Equal("mobile", fn.DeviceType);
        Assert.Equal("instagram", fn.UtmSource);
        Assert.Equal(3, fn.Sessions);
        Assert.Equal(1, fn.PageViews);
        Assert.Equal(1, fn.ProductViews);
        Assert.Equal(1, fn.AddToCartSessions);
        Assert.Equal(1, fn.CheckoutStepSessions);
        Assert.Equal(1, fn.PurchaseSessions);
        Assert.Equal(900000m, fn.PurchaseRevenue);

        // Assert: DailyProductMetrics
        var pm = Assert.Single(dashboard.TopProducts);
        Assert.Equal("12", pm.ProductId);
        Assert.Equal(1, pm.Impressions);
        Assert.Equal(1, pm.Clicks);
        Assert.Equal(1, pm.Views);
        Assert.Equal(1, pm.AddToCartCount);
        Assert.Equal(1, pm.PurchaseCount);
        Assert.Equal(2, pm.PurchaseQuantity);
        Assert.Equal(900000m, pm.PurchaseRevenue);

        // Assert: DailySearchMetrics (zero-result demand + search click-through)
        var sm = Assert.Single(dashboard.TopSearches);
        Assert.Equal("dior sauvage", sm.SearchTerm);
        Assert.Equal(2, sm.SearchCount);
        Assert.Equal(1, sm.ZeroResultCount);
        Assert.Equal(1, sm.ClickThroughCount);
        Assert.Single(dashboard.ZeroResultSearches);

        // Assert: DailyBannerMetrics (CTR = 1 / 2 = 50%)
        var bm = Assert.Single(dashboard.Banners);
        Assert.Equal("hero-1", bm.BannerId);
        Assert.Equal("home_hero", bm.Placement);
        Assert.Equal(2, bm.Impressions);
        Assert.Equal(1, bm.Clicks);
        Assert.Equal(50.0, bm.CtrPercent);

        // Assert: DailyWebVitals (LCP samples: 1800 good, 3200 needs-improvement, 4600 poor -> P50 = 3200)
        var wv = Assert.Single(dashboard.WebVitals);
        Assert.Equal("LCP", wv.MetricName);
        Assert.Equal("product", wv.RouteGroup);
        Assert.Equal(3, wv.SampleCount);
        Assert.Equal(3200.0, wv.P50Value);
        Assert.Equal(1, wv.GoodCount);
        Assert.Equal(1, wv.NeedsImprovementCount);
        Assert.Equal(1, wv.PoorCount);

        // Assert: Cache hit returns exact same cached snapshot without re-querying DB
        var cachedDashboard = await readService.GetDashboardAsync(targetDay, targetDay, top: 20);
        Assert.Equal(dashboard.GeneratedAtUtc, cachedDashboard.GeneratedAtUtc);

        // Act: New purchase arrives + next rollup cycle runs -> cache is invalidated automatically!
        await writer.WriteBatchAsync(new[]
        {
            Ev("purchase", targetDay, "s2", "product", "12", 450000m, 1, path: "/order-complete")
        });
        await rollupService.AggregateDateAsync(targetDay);

        var refreshedDashboard = await readService.GetDashboardAsync(targetDay, targetDay, top: 20);
        Assert.Equal(1350000m, Assert.Single(refreshedDashboard.TopProducts).PurchaseRevenue);
        Assert.Equal(2, Assert.Single(refreshedDashboard.Funnel).PurchaseSessions);

        // Act & Assert: Retention purge removes >90-day old raw events while keeping targetDay events
        var purged = await rollupService.PurgeExpiredRawEventsAsync(retentionDays: 90);
        Assert.Equal(1, purged);
        Assert.Equal(16, await _appDbContext.UserActivities.CountAsync());
    }

    private static async Task WaitForFlushedAsync(IActivityIngestionQueue queue, long expectedMinimum, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (queue.FlushedTotal >= expectedMinimum && queue.ApproximateCount == 0)
                return;

            await Task.Delay(30);
        }

        throw new TimeoutException($"Timed out waiting for queue to flush >= {expectedMinimum} events. Flushed={queue.FlushedTotal}, Remaining={queue.ApproximateCount}");
    }

    public void Dispose()
    {
        _appDbContext.Dispose();
        _connection.Dispose();
    }
}
