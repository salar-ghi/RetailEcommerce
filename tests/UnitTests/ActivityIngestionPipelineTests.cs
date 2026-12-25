using System.Reflection;
using System.Text.Json;
using Application.Common;
using Application.DTOs;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Presentation.Controllers;
using Xunit;

namespace UnitTests;

public class ActivityIngestionPipelineTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _appOptions;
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

        _appOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        _appDbContext = new SqliteAppDbContext(_appOptions);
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

        // Same IP stays correlatable across days in the same UTC month, then rotates next month.
        var nextDayHash = ActivityEventNormalizer.ComputeRollingIpHash("203.0.113.10", receivedDay1.AddDays(1), "test-secret-salt");
        Assert.Equal(guestRecord.IpHash, nextDayHash);
        var nextMonthHash = ActivityEventNormalizer.ComputeRollingIpHash("203.0.113.10", receivedDay1.AddMonths(1), "test-secret-salt");
        Assert.NotEqual(guestRecord.IpHash, nextMonthHash);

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

    [Fact]
    public void ActivityController_EnforcesAdminAuthorizeOnReadEndpoints_AndAllowAnonymousStrictlyOnIngest()
    {
        var controllerType = typeof(ActivityController);
        var classAuth = controllerType.GetCustomAttribute<AuthorizeAttribute>(inherit: true);
        Assert.NotNull(classAuth);
        Assert.Equal("Admin,Manager,Analytics,Developer", classAuth!.Roles);

        var actionMethods = controllerType
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any())
            .ToList();

        Assert.NotEmpty(actionMethods);

        var anonymousActions = actionMethods
            .Where(m => m.GetCustomAttribute<AllowAnonymousAttribute>(inherit: true) != null)
            .Select(m => m.Name)
            .OrderBy(n => n)
            .ToArray();

        Assert.Equal(new[] { nameof(ActivityController.Track), nameof(ActivityController.TrackBatch) }, anonymousActions);

        // Every GET/admin endpoint must NOT allow anonymous access
        foreach (var method in actionMethods)
        {
            if (method.Name is nameof(ActivityController.Track) or nameof(ActivityController.TrackBatch))
                continue;

            Assert.Null(method.GetCustomAttribute<AllowAnonymousAttribute>(inherit: true));
        }
    }

    [Fact]
    public async Task Pipeline_FixesCheckoutFrictionBundledWebVitalsOrderProductAttribution_AndNewScaleRollups()
    {
        // Arrange: Seed transactional catalog, banners, users, and orders in SQLite AppDbContext
        var targetDay = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc);

        var customer = new User
        {
            Id = "cust-1",
            Username = "sara.m",
            FirstName = "سارا",
            LastName = "محمدی",
            PhoneNumber = "09121112233",
            Email = "sara@example.com",
            PasswordHash = "hash",
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            IsActive = true
        };
        var brand = new Brand { Id = 10, Name = "Dior", Description = "Luxury" };
        var category = new Category { Id = 20, Name = "عطر مردانه", Description = "Perfume" };

        var prodWithIntro = new Product
        {
            Id = 101,
            Name = "Sauvage Elixir",
            Description = "Desc",
            StorageLocationNote = string.Empty,
            CategoryId = 20,
            BrandId = 10,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            PricingStrategy = "latest",
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "images/products/p101.webp", IsPrimary = true, Description = string.Empty }
            },
            ContentBlocks = new List<ProductContentBlock>
            {
                new() { Type = "heading", Text = "معرفی کامل", SortOrder = 0 }
            },
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = "B-101",
                    CostPrice = 500000m,
                    SellingPrice = 850000m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = targetDay.AddDays(-1),
                    Quantity = 10,
                    Notes = string.Empty
                }
            },
            Stocks = new List<ProductStock>
            {
                new() { Quantity = 10, ReservedQuantity = 0 }
            }
        };

        var prodOos = new Product
        {
            Id = 102,
            Name = "Oud Wood",
            Description = "Desc",
            StorageLocationNote = string.Empty,
            CategoryId = 20,
            BrandId = 10,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.OutOfStock,
            PricingStrategy = "fifo",
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "images/products/p102.webp", IsPrimary = true, Description = string.Empty }
            },
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = "B-102",
                    CostPrice = 200000m,
                    SellingPrice = 300000m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = targetDay.AddDays(-2),
                    Quantity = 0,
                    Notes = string.Empty
                }
            },
            Stocks = new List<ProductStock>
            {
                new() { Quantity = 0, ReservedQuantity = 0 }
            }
        };

        var banner = new Banner
        {
            Id = 7,
            Name = "جشنواره یلدا",
            ImageUrl = "images/banners/b7.webp",
            Type = BannerType.Advertisement,
            Size = BannerSize.Large,
            Priority = 1,
            IsActive = true
        };

        var completedOrder = new Order
        {
            Id = "ord-100",
            CustomerId = "cust-1",
            Status = OrderStatus.Processing,
            CreatedTime = targetDay.AddHours(3),
            DiscountAmount = 0m,
            Items = new List<OrderItem>
            {
                new() { ProductId = 101, Quantity = 2m, UnitPrice = 850000m, DiscountedPrice = 850000m }
            }
        };

        var cancelledOrder = new Order
        {
            Id = "ord-cancelled",
            CustomerId = "cust-1",
            Status = OrderStatus.Cancelled,
            CreatedTime = targetDay.AddHours(4),
            DiscountAmount = 0m,
            Items = new List<OrderItem>
            {
                new() { ProductId = 102, Quantity = 5m, UnitPrice = 300000m, DiscountedPrice = 300000m }
            }
        };

        _appDbContext.Users.Add(customer);
        _appDbContext.Brands.Add(brand);
        _appDbContext.Categories.Add(category);
        _appDbContext.Products.AddRange(prodWithIntro, prodOos);
        _appDbContext.Banners.Add(banner);
        _appDbContext.Orders.AddRange(completedOrder, cancelledOrder);
        await _appDbContext.SaveChangesAsync();

        var scopeFactory = new TestAppScopeFactory(_appOptions);
        var queue = new ActivityIngestionQueue(capacity: 100);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ActivityTracking:IpHashSalt"] = "salt" })
            .Build();
        var activityService = new UserActivityService(_unitOfWork, _mapper, queue, config);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var analyticsCache = new ActivityAnalyticsCache(memoryCache, NullLogger<ActivityAnalyticsCache>.Instance);
        var batchWriter = new ActivityBatchWriter(_activityDbFactory, NullLogger<ActivityBatchWriter>.Instance);
        var rollupService = new ActivityRollupService(_activityDbFactory, NullLogger<ActivityRollupService>.Instance, analyticsCache, scopeFactory);
        var readService = new ActivityAnalyticsReadService(_activityDbFactory, analyticsCache, scopeFactory);

        static Dictionary<string, JsonElement>? Json(string raw) =>
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(raw);

        // Batch 1: Unauthenticated guest session sends banner click, views, OOS variant, checkout_friction,
        // isZeroResult search, filter_applied, promo_apply, and bundled web_vitals!
        var batch1 = new ActivityBatchRequest
        {
            SessionId = "sess-u1",
            AnonymousId = "anon-u1",
            Context = new ActivitySessionContextDto
            {
                DeviceType = "mobile",
                Viewport = "390x844",
                UtmSource = "instagram",
                UtmCampaign = "yalda"
            },
            Events = new List<ActivityEventDto>
            {
                new() { EventId = Guid.NewGuid().ToString(), EventType = "banner_impression", OccurredAt = targetDay.AddHours(1), EntityType = "banner", EntityId = "7", Metadata = Json("{\"placement\":\"home_hero\"}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "banner_click", OccurredAt = targetDay.AddHours(1).AddMinutes(1), EntityType = "banner", EntityId = "7", Metadata = Json("{\"placement\":\"home_hero\"}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "product_view", OccurredAt = targetDay.AddHours(1).AddMinutes(2), EntityType = "product", EntityId = "101", Value = 850000m, Path = "/product/101" },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "product_view", OccurredAt = targetDay.AddHours(1).AddMinutes(3), EntityType = "product", EntityId = "102", Value = 300000m, Path = "/product/102" },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "product_variant_select", OccurredAt = targetDay.AddHours(1).AddMinutes(4), EntityType = "product", EntityId = "102", Metadata = Json("{\"inStock\":false}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "add_to_cart", OccurredAt = targetDay.AddHours(1).AddMinutes(5), EntityType = "product", EntityId = "101", Value = 850000m, Quantity = 2 },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "checkout_step", OccurredAt = targetDay.AddHours(1).AddMinutes(6), EntityType = "checkout", EntityId = "1", Value = 1700000m, Path = "/checkout", Metadata = Json("{\"step\":1,\"stepName\":\"shipping\"}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "checkout_friction", OccurredAt = targetDay.AddHours(1).AddMinutes(7), EntityType = "checkout", EntityId = "phone", Path = "/checkout", Metadata = Json("{\"step\":1,\"stepLabel\":\"اطلاعات ارسال\",\"field\":\"phone\",\"reason\":\"invalid_format\"}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "search_performed", OccurredAt = targetDay.AddHours(1).AddMinutes(8), EntityType = "search", EntityId = "شامپو خاص", Path = "/search", Metadata = Json("{\"isZeroResult\":true}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "filter_applied", OccurredAt = targetDay.AddHours(1).AddMinutes(9), EntityType = "category", EntityId = "perfume", Path = "/category/perfume", Metadata = Json("{\"brands\":[\"Dior\"],\"attrKeys\":[\"volume\"],\"isZeroResult\":true,\"inStock\":true}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "promo_code_attempt", OccurredAt = targetDay.AddHours(1).AddMinutes(10), EntityType = "checkout", EntityId = "YALDA20", Metadata = Json("{\"code\":\"YALDA20\",\"applied\":false,\"failReason\":\"expired\"}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "web_vitals", OccurredAt = targetDay.AddHours(1).AddMinutes(11), EntityType = "performance", EntityId = null, Path = "/product/101", Metadata = Json("{\"lcpMs\":2100,\"ttfbMs\":420,\"cls\":0.08}") }
            }
        };

        var enqueue1 = activityService.EnqueueBatch(batch1, new ActivityRequestContext(null, "198.51.100.1", "Mobile Safari", targetDay.AddHours(2)));
        Assert.Equal(12, enqueue1.Accepted);
        Assert.Equal(0, enqueue1.Rejected);

        // Batch 2: Authenticated cust-1 completes checkout step 3 and a purchase with metadata.productIds fallback
        var batch2 = new ActivityBatchRequest
        {
            SessionId = "sess-u1",
            AnonymousId = "anon-u1",
            Context = new ActivitySessionContextDto { DeviceType = "mobile" },
            Events = new List<ActivityEventDto>
            {
                new() { EventId = Guid.NewGuid().ToString(), EventType = "checkout_step", OccurredAt = targetDay.AddHours(2), EntityType = "checkout", EntityId = "3", Value = 1700000m, Path = "/checkout", Metadata = Json("{\"step\":3,\"stepName\":\"review\"}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "purchase", OccurredAt = targetDay.AddHours(3), EntityType = "order", EntityId = "ord-100", Value = 1700000m, Quantity = 2, Path = "/order-complete", Metadata = Json("{\"orderId\":\"ord-100\",\"productIds\":[\"101\"]}") },
                new() { EventId = Guid.NewGuid().ToString(), EventType = "purchase", OccurredAt = targetDay.AddHours(3), EntityType = "order", EntityId = "ord-meta-only", Value = 300000m, Quantity = 1, Path = "/order-complete", Metadata = Json("{\"orderId\":\"ord-meta-only\",\"productIds\":[\"102\"]}") }
            }
        };

        var enqueue2 = activityService.EnqueueBatch(batch2, new ActivityRequestContext("cust-1", "198.51.100.1", "Mobile Safari", targetDay.AddHours(3).AddMinutes(1)));
        Assert.Equal(3, enqueue2.Accepted);

        var drained = new List<ActivityRecord>();
        while (queue.Reader.TryRead(out var item))
            drained.Add(item);
        Assert.Equal(15, drained.Count);

        await batchWriter.WriteBatchAsync(drained);

        // Act: Run daily rollup
        var rollup = await rollupService.AggregateDateAsync(targetDay);
        Assert.True(rollup.WebVitalsUpserted >= 3);
        Assert.Equal(1, rollup.CheckoutFrictionMetricsUpserted);
        Assert.True(rollup.CheckoutStepMetricsUpserted >= 2);
        Assert.Equal(1, rollup.FilterGapMetricsUpserted);
        Assert.True(rollup.PricingStrategyMetricsUpserted >= 2);
        Assert.Equal(1, rollup.PromoMetricsUpserted);

        // Assert P1 web_vitals expansion (LCP, TTFB, CLS all present)
        var dashboard = await readService.GetDashboardAsync(targetDay, targetDay, top: 20);
        Assert.Contains(dashboard.WebVitals, v => v.MetricName == "LCP" && v.RouteGroup == "product" && v.SampleCount == 1 && Math.Abs(v.P50Value - 2100) < 0.1);
        Assert.Contains(dashboard.WebVitals, v => v.MetricName == "TTFB" && v.RouteGroup == "product" && v.SampleCount == 1 && Math.Abs(v.P50Value - 420) < 0.1);
        Assert.Contains(dashboard.WebVitals, v => v.MetricName == "CLS" && v.RouteGroup == "product" && v.SampleCount == 1 && Math.Abs(v.P50Value - 0.08) < 0.001);

        // Assert P1 Product purchase attribution + catalog enrichment (Cancelled order excluded!)
        var p101Metric = Assert.Single(dashboard.TopProducts, p => p.ProductId == "101");
        Assert.Equal("Sauvage Elixir", p101Metric.ProductName);
        Assert.Equal("عطر مردانه", p101Metric.CategoryName);
        Assert.Equal("images/products/p101_thumb.webp", p101Metric.CoverImage);
        Assert.True(p101Metric.InStock);
        Assert.True(p101Metric.HasIntroduction);
        Assert.Equal("latest", p101Metric.PricingStrategy);
        Assert.Equal(1, p101Metric.PurchaseCount);
        Assert.Equal(2, p101Metric.PurchaseQuantity);
        Assert.Equal(1700000m, p101Metric.PurchaseRevenue);

        var p102Metric = Assert.Single(dashboard.TopProducts, p => p.ProductId == "102");
        Assert.False(p102Metric.InStock);
        Assert.False(p102Metric.HasIntroduction);
        Assert.Equal("fifo", p102Metric.PricingStrategy);
        Assert.Equal(1, p102Metric.OosVariantSelectCount);
        Assert.Equal(1, p102Metric.PurchaseCount); // Only metadata fallback; cancelled Order excluded
        Assert.Equal(300000m, p102Metric.PurchaseRevenue);

        // Assert Intro comparison (1 product with intro vs 1 without intro)
        Assert.NotNull(dashboard.IntroComparison);
        Assert.Equal(1, dashboard.IntroComparison!.WithIntroViews);
        Assert.Equal(1, dashboard.IntroComparison.WithoutIntroViews);
        Assert.True(dashboard.IntroComparison.WithIntroAddToCartPct > dashboard.IntroComparison.WithoutIntroAddToCartPct);

        // Assert P2 search isZeroResult detection
        var zeroSearch = Assert.Single(dashboard.ZeroResultSearches, s => s.SearchTerm == "شامپو خاص");
        Assert.Equal(1, zeroSearch.ZeroResultCount);

        // Assert Banner enrichment + click revenue attribution
        var bannerMetric = Assert.Single(dashboard.Banners, b => b.BannerId == "7");
        Assert.Equal("جشنواره یلدا", bannerMetric.BannerName);
        Assert.True(bannerMetric.AttributedOrders >= 1);
        Assert.True(bannerMetric.AttributedRevenue >= 1700000m);

        // Assert Checkout step + friction endpoint
        var frictionReport = await readService.GetCheckoutFrictionAsync(targetDay, targetDay);
        Assert.Contains(frictionReport.Steps, s => s.Step == 1 && s.DistinctSessions == 1);
        Assert.Contains(frictionReport.Steps, s => s.Step == 3 && s.DistinctSessions == 1);
        var fieldFriction = Assert.Single(frictionReport.Friction);
        Assert.Equal(1, fieldFriction.Step);
        Assert.Equal("phone", fieldFriction.InvalidField);
        Assert.Equal("invalid_format", fieldFriction.TopReason);
        Assert.Equal(1, fieldFriction.ErrorCount);

        // Assert Filter gaps endpoint
        var gaps = await readService.GetFilterGapsAsync(targetDay, targetDay, zeroResultsOnly: true);
        var gap = Assert.Single(gaps);
        Assert.Equal("perfume", gap.CategorySlug);
        Assert.Equal(1, gap.ZeroResultCount);

        // Assert Pricing strategy & Promo endpoint
        var pricingPromo = await readService.GetPricingPromoAsync(targetDay, targetDay);
        Assert.Contains(pricingPromo.Strategies, s => s.PricingStrategy == "latest" && s.Views == 1 && s.Revenue == 1700000m);
        Assert.Contains(pricingPromo.Strategies, s => s.PricingStrategy == "fifo" && s.Views == 1);
        var promo = Assert.Single(pricingPromo.Promos);
        Assert.Equal("YALDA20", promo.Code);
        Assert.Equal(1, promo.FailCount);
        Assert.Equal("expired", promo.TopFailReason);

        // Assert Stitched Per-User Behavior Summary + User profile join + segment filter
        var usersPage = await readService.GetUsersSummaryAsync(targetDay, targetDay, segment: "friction_hit", search: "سارا", page: 1, pageSize: 10);
        var userSummary = Assert.Single(usersPage.Items);
        Assert.Equal("cust-1", userSummary.UserId);
        Assert.False(userSummary.IsAnonymous);
        Assert.Equal("سارا محمدی", userSummary.FullName);
        Assert.Equal("sara.m", userSummary.Username);
        Assert.Equal("09121112233", userSummary.PhoneNumber);
        Assert.Equal(1, userSummary.CheckoutFrictionCount);
        Assert.Equal(1, userSummary.ZeroResultSearches);
        Assert.True(userSummary.TotalRevenue >= 1700000m);
    }

    [Fact]
    public async Task MultiDayReadQueries_GroupAcrossDateRangeBeforeTakingTopN()
    {
        // Arrange: 3 days of summary rows where multi-day totals beat a single-day spike
        var day1 = new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc);
        var day2 = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);
        var day3 = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);

        await using (var db = _activityDbFactory.CreateDbContext())
        {
            db.DailyProductMetrics.AddRange(
                // Product A: 100 views/day x 3 days = 300 total (lowest single day, highest multi-day!)
                new DailyProductMetric { MetricDateUtc = day1, ProductId = "prod-A", ProductName = "Prod A", Views = 100, PurchaseRevenue = 500m },
                new DailyProductMetric { MetricDateUtc = day2, ProductId = "prod-A", ProductName = "Prod A", Views = 100, PurchaseRevenue = 500m },
                new DailyProductMetric { MetricDateUtc = day3, ProductId = "prod-A", ProductName = "Prod A", Views = 100, PurchaseRevenue = 500m },
                // Product B: 120 views/day x 2 days = 240 total
                new DailyProductMetric { MetricDateUtc = day1, ProductId = "prod-B", ProductName = "Prod B", Views = 120, PurchaseRevenue = 400m },
                new DailyProductMetric { MetricDateUtc = day2, ProductId = "prod-B", ProductName = "Prod B", Views = 120, PurchaseRevenue = 400m },
                // Product C & D: only Day 3 with 150 and 130 views
                new DailyProductMetric { MetricDateUtc = day3, ProductId = "prod-C", ProductName = "Prod C", Views = 150, PurchaseRevenue = 150m },
                new DailyProductMetric { MetricDateUtc = day3, ProductId = "prod-D", ProductName = "Prod D", Views = 130, PurchaseRevenue = 130m });

            db.DailySearchMetrics.AddRange(
                new DailySearchMetric { MetricDateUtc = day1, SearchTerm = "term-A", SearchCount = 40, ZeroResultCount = 10 },
                new DailySearchMetric { MetricDateUtc = day2, SearchTerm = "term-A", SearchCount = 40, ZeroResultCount = 10 },
                new DailySearchMetric { MetricDateUtc = day3, SearchTerm = "term-B", SearchCount = 55, ZeroResultCount = 5 },
                new DailySearchMetric { MetricDateUtc = day3, SearchTerm = "term-C", SearchCount = 50, ZeroResultCount = 0 });

            db.DailyBannerMetrics.AddRange(
                new DailyBannerMetric { MetricDateUtc = day1, BannerId = "b-A", Placement = "hero", DeviceType = "mobile", Impressions = 300, Clicks = 30 },
                new DailyBannerMetric { MetricDateUtc = day2, BannerId = "b-A", Placement = "hero", DeviceType = "mobile", Impressions = 300, Clicks = 30 },
                new DailyBannerMetric { MetricDateUtc = day3, BannerId = "b-B", Placement = "hero", DeviceType = "mobile", Impressions = 350, Clicks = 35 },
                new DailyBannerMetric { MetricDateUtc = day3, BannerId = "b-C", Placement = "hero", DeviceType = "mobile", Impressions = 310, Clicks = 31 });

            await db.SaveChangesAsync();
        }

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cache = new ActivityAnalyticsCache(memoryCache, NullLogger<ActivityAnalyticsCache>.Instance);
        var readService = new ActivityAnalyticsReadService(_activityDbFactory, cache);

        // Act: Request top = 2 across [day1, day3]
        var topProducts = await readService.GetProductMetricsAsync(day1, day3, top: 2);
        var topSearches = await readService.GetSearchMetricsAsync(day1, day3, top: 2);
        var topBanners = await readService.GetBannerMetricsAsync(day1, day3, top: 2);

        // Assert: True SQL-grouped multi-day totals without duplicates!
        Assert.Equal(2, topProducts.Count);
        Assert.Equal("prod-A", topProducts[0].ProductId);
        Assert.Equal(300, topProducts[0].Views);
        Assert.Equal(1500m, topProducts[0].PurchaseRevenue);
        Assert.Equal("prod-B", topProducts[1].ProductId);
        Assert.Equal(240, topProducts[1].Views);

        Assert.Equal(2, topSearches.Count);
        Assert.Equal("term-A", topSearches[0].SearchTerm);
        Assert.Equal(80, topSearches[0].SearchCount);
        Assert.Equal("term-B", topSearches[1].SearchTerm);

        Assert.Equal(2, topBanners.Count);
        Assert.Equal("b-A", topBanners[0].BannerId);
        Assert.Equal(600, topBanners[0].Impressions);
        Assert.Equal(60, topBanners[0].Clicks);
        Assert.Equal(10.0, topBanners[0].CtrPercent);
    }

    [Fact]
    public async Task BehaviorGoalService_CrudPersistsQueriesAndDeletesGoals()
    {
        var service = new BehaviorGoalService(_activityDbFactory);

        var createdTeam = await service.CreateGoalAsync(
            new CreateBehaviorGoalRequest
            {
                Title = "نرخ تبدیل کلی فروشگاه",
                MetricKey = "conversionRate",
                TargetValue = 3.5m,
                Unit = "%",
                Direction = "higher_better",
                Range = "30d",
                TeamOwner = "marketing",
                Notes = "هدف فصل زمستان"
            },
            createdByUserId: "admin-1");

        var createdPersonal = await service.CreateGoalAsync(
            new CreateBehaviorGoalRequest
            {
                Title = "کاهش خطای فرم چک‌اوت",
                MetricKey = "checkoutFrictionRate",
                TargetValue = 5m,
                Unit = "%",
                Direction = "lower_better",
                Range = "7d",
                TeamOwner = "product",
                UserId = "mgr-2"
            },
            createdByUserId: "mgr-2");

        Assert.False(string.IsNullOrWhiteSpace(createdTeam.Id));

        var teamGoals = await service.GetGoalsAsync();
        Assert.Single(teamGoals);

        var allGoals = await service.GetGoalsAsync(includeAll: true);
        Assert.Equal(2, allGoals.Count);

        var mgrGoals = await service.GetGoalsAsync(userId: "mgr-2");
        Assert.Equal(2, mgrGoals.Count); // team-wide (UserId == null) + mgr-2 personal goal

        var deleted = await service.DeleteGoalAsync(createdPersonal.Id);
        Assert.True(deleted);
        Assert.False(await service.DeleteGoalAsync(createdPersonal.Id));

        var remaining = await service.GetGoalsAsync();
        var only = Assert.Single(remaining);
        Assert.Equal(createdTeam.Id, only.Id);
    }

    private sealed class TestAppScopeFactory : IServiceScopeFactory
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestAppScopeFactory(DbContextOptions<AppDbContext> options) => _options = options;

        public IServiceScope CreateScope() => new TestScope(new SqliteAppDbContext(_options));

        private sealed class TestScope : IServiceScope, IServiceProvider
        {
            private readonly AppDbContext _db;

            public TestScope(AppDbContext db) => _db = db;

            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType) =>
                serviceType == typeof(AppDbContext) ? _db : null;

            public void Dispose() => _db.Dispose();
        }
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
