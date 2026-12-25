using System.Net;
using System.Security.Claims;
using Application.Common;
using Application.DTOs;
using Application.Helper;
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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Presentation.Controllers;
using Xunit;

namespace UnitTests;

public class BehaviorTrackingUpgradeTests : IDisposable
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

    private sealed class SqliteActivityDbContext : ActivityDbContext
    {
        public SqliteActivityDbContext(DbContextOptions<ActivityDbContext> options) : base(options) { }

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

    public BehaviorTrackingUpgradeTests()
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
        _unitOfWork = new UnitOfWork(_appDbContext, new Mock<IDistributedCache>().Object);

        var config = new TypeAdapterConfig();
        new UserActivityMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);
    }

    [Fact]
    public void ClientIpResolver_RespectsCdnAndProxyHeaderPrecedence_AndSkipsPrivateXffHops()
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("172.18.0.5");

        // Falls back to RemoteIpAddress when no headers exist
        Assert.Equal("172.18.0.5", ClientIpResolver.Resolve(ctx));

        // Skips private/loopback hops in X-Forwarded-For and picks first public IP (strips port)
        ctx.Request.Headers["X-Forwarded-For"] = "127.0.0.1, 10.0.0.2, 192.168.1.9, 5.120.42.99:54321, 8.8.8.8";
        Assert.Equal("5.120.42.99", ClientIpResolver.Resolve(ctx));

        // X-Real-IP overrides X-Forwarded-For
        ctx.Request.Headers["X-Real-IP"] = "::ffff:198.51.100.25";
        Assert.Equal("198.51.100.25", ClientIpResolver.Resolve(ctx));

        // Ar-Real-IP overrides X-Real-IP
        ctx.Request.Headers["Ar-Real-IP"] = "203.0.113.44";
        Assert.Equal("203.0.113.44", ClientIpResolver.Resolve(ctx));

        // CF-Connecting-IP has highest precedence (supports bracketed IPv6 with port)
        ctx.Request.Headers["CF-Connecting-IP"] = "[2001:db8:85a3::8a2e:370:7334]:443";
        Assert.Equal("2001:db8:85a3::8a2e:370:7334", ClientIpResolver.Resolve(ctx));

        // Masking helpers
        Assert.Equal("5.120.42.x", ActivityEventNormalizer.MaskIpAddress("5.120.42.99"));
        Assert.Equal("2001:db8:85a3::/48", ActivityEventNormalizer.MaskIpAddress("2001:0db8:85a3:0000:0000:8a2e:0370:7334"));
    }

    [Fact]
    public async Task BatchWriter_PersistsIpAndVisitorProfile_AndStitchWorkerRetroactivelyLinksActivitiesAndMetrics()
    {
        var stitchQueue = new IdentityStitchQueue();
        var ingestQueue = new ActivityIngestionQueue();
        var activityService = new UserActivityService(_unitOfWork, _mapper, ingestQueue);
        var writer = new ActivityBatchWriter(_activityDbFactory, NullLogger<ActivityBatchWriter>.Instance, stitchQueue);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var analyticsCache = new ActivityAnalyticsCache(memoryCache, NullLogger<ActivityAnalyticsCache>.Instance);
        var rollupService = new ActivityRollupService(_activityDbFactory, NullLogger<ActivityRollupService>.Instance, analyticsCache);
        var readService = new ActivityAnalyticsReadService(_activityDbFactory, analyticsCache);
        var stitchWorker = new IdentityStitchWorker(stitchQueue, _activityDbFactory, NullLogger<IdentityStitchWorker>.Instance, rollupService, analyticsCache);

        var day1 = DateTime.UtcNow.Date.AddDays(-2).AddHours(10);
        var day2 = DateTime.UtcNow.Date.AddDays(-1).AddHours(12);

        // Anonymous visitor lands on day1 with first-touch UTM & referrer
        activityService.EnqueueBatch(
            new ActivityBatchRequest
            {
                SessionId = "s-anon-1",
                AnonymousId = "anon-retro-1",
                Context = new ActivitySessionContextDto
                {
                    DeviceType = "mobile",
                    Viewport = "390x844",
                    Language = "fa-IR",
                    Timezone = "Asia/Tehran",
                    Referrer = "https://instagram.com",
                    LandingPath = "/campaign/yalda",
                    UtmSource = "instagram",
                    UtmMedium = "social",
                    UtmCampaign = "yalda_1405"
                },
                Events = new List<ActivityEventDto>
                {
                    new() { EventId = Guid.NewGuid().ToString("D"), EventType = "page_view", OccurredAt = day1, Path = "/campaign/yalda" },
                    new() { EventId = Guid.NewGuid().ToString("D"), EventType = "product_view", OccurredAt = day1.AddMinutes(2), EntityType = "product", EntityId = "77", Path = "/product/77" }
                }
            },
            new ActivityRequestContext(null, "5.120.42.99", "Mozilla/5.0 (Linux; Android 14) Chrome/125.0 Mobile", day1.AddMinutes(3)));

        // Second anonymous visit on day2 with updated IP/path/UTM
        activityService.EnqueueBatch(
            new ActivityBatchRequest
            {
                SessionId = "s-anon-2",
                AnonymousId = "anon-retro-1",
                Context = new ActivitySessionContextDto
                {
                    DeviceType = "desktop",
                    Viewport = "1440x900",
                    Language = "fa-IR",
                    UtmSource = "google",
                    UtmCampaign = "brand_search"
                },
                Events = new List<ActivityEventDto>
                {
                    new() { EventId = Guid.NewGuid().ToString("D"), EventType = "add_to_cart", OccurredAt = day2, EntityType = "product", EntityId = "77", Value = 250000m, Quantity = 1, Path = "/basket" }
                }
            },
            new ActivityRequestContext(null, "185.10.20.30", "Mozilla/5.0 (Windows NT 10.0) Chrome/126.0", day2.AddMinutes(1)));

        var drained = new List<ActivityRecord>();
        while (ingestQueue.Reader.TryRead(out var rec))
            drained.Add(rec);
        await writer.WriteBatchAsync(drained);

        // Verify raw IP + masked IP + VisitorProfile first/last-touch preservation
        var profile = await _appDbContext.VisitorProfiles.SingleAsync(p => p.AnonymousId == "anon-retro-1");
        Assert.Null(profile.LinkedUserId);
        Assert.Equal("185.10.20.30", profile.LastIpAddress);
        Assert.Equal("185.10.20.x", profile.LastIpMasked);
        Assert.Equal("desktop", profile.LastDeviceType);
        Assert.Equal("1440x900", profile.LastViewport);
        Assert.Equal("fa-IR", profile.LastLanguage);
        Assert.Equal("Asia/Tehran", profile.LastTimezone);
        Assert.Equal("https://instagram.com", profile.FirstReferrer);
        Assert.Equal("/campaign/yalda", profile.FirstLandingPath);
        Assert.Equal("/basket", profile.LastPath);
        Assert.Equal("instagram", profile.FirstUtmSource);
        Assert.Equal("google", profile.LastUtmSource);
        Assert.Equal(3, profile.TotalEvents);

        // Pre-rollup both dates as anonymous
        await rollupService.AggregateDateAsync(day1.Date);
        await rollupService.AggregateDateAsync(day2.Date);
        Assert.All(await _appDbContext.DailyUserMetrics.ToListAsync(), m => Assert.True(m.IsAnonymous));

        // Login succeeds with X-Anonymous-Id header -> enqueues non-blocking stitch job
        var userServiceMock = new Mock<IUserService>();
        userServiceMock.Setup(x => x.AuthenticateAsync(It.IsAny<LoginDto>()))
            .ReturnsAsync(AuthResult.Success("jwt", "refresh", new UserDto { Id = "user-retro-42", Username = "ali" }));

        var authController = new AuthController(userServiceMock.Object, new Mock<IJwtTokenGenerator>().Object, null, stitchQueue)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        authController.Request.Headers["X-Anonymous-Id"] = "anon-retro-1";
        await authController.Login(new LoginDto { PhoneNumber = "09120000000", Password = "secret" });

        Assert.True(stitchQueue.Reader.TryRead(out var job));
        Assert.Equal("anon-retro-1", job.AnonymousId);
        Assert.Equal("user-retro-42", job.UserId);

        // Process stitch job
        await stitchWorker.ProcessJobAsync(job);

        // Verify UserAnonymousLinks, VisitorProfile.LinkedUserId, UserActivities backfill, and DailyUserMetrics reconciliation
        Assert.Single(await _appDbContext.UserAnonymousLinks.Where(l => l.AnonymousId == "anon-retro-1" && l.UserId == "user-retro-42").ToListAsync());

        var stitchedProfile = await _appDbContext.VisitorProfiles.SingleAsync(p => p.AnonymousId == "anon-retro-1");
        Assert.Equal("user-retro-42", stitchedProfile.LinkedUserId);

        var stitchedActivities = await _appDbContext.UserActivities.ToListAsync();
        Assert.Equal(3, stitchedActivities.Count);
        Assert.All(stitchedActivities, a => Assert.Equal("user-retro-42", a.UserId));

        var stitchedMetrics = await _appDbContext.DailyUserMetrics.ToListAsync();
        Assert.Equal(2, stitchedMetrics.Count);
        Assert.All(stitchedMetrics, m =>
        {
            Assert.False(m.IsAnonymous);
            Assert.Equal("user-retro-42", m.UserId);
            Assert.Equal("u:user-retro-42", m.VisitorKey);
        });

        // Verify Admin sees raw LastIpAddress while Analytics only sees LastIpMasked (and cache isn't polluted)
        var activityController = new ActivityController(activityService, readService, rollupService);

        activityController.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "Analytics") }, "test"))
            }
        };
        var analyticsUsersOk = Assert.IsType<OkObjectResult>((await activityController.GetUsersBehaviorSummary(day1.Date, day2.Date)).Result);
        var analyticsUsers = Assert.IsType<PagedResultDto<UserBehaviorSummaryDto>>(analyticsUsersOk.Value);
        var analyticsRow = Assert.Single(analyticsUsers.Items);
        Assert.Null(analyticsRow.LastIpAddress);
        Assert.Equal("185.10.20.x", analyticsRow.LastIpMasked);
        Assert.True(analyticsRow.IsStitchedFromAnonymous);
        Assert.Equal("https://instagram.com", analyticsRow.FirstReferrer);
        Assert.Equal("/campaign/yalda", analyticsRow.FirstLandingPath);
        Assert.Equal("/basket", analyticsRow.LastPath);

        activityController.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "Admin") }, "test"))
            }
        };
        var adminUsersOk = Assert.IsType<OkObjectResult>((await activityController.GetUsersBehaviorSummary(day1.Date, day2.Date)).Result);
        var adminUsers = Assert.IsType<PagedResultDto<UserBehaviorSummaryDto>>(adminUsersOk.Value);
        Assert.Equal("185.10.20.30", Assert.Single(adminUsers.Items).LastIpAddress);

        // Non-blocking Track (default sync=false -> 202 Accepted) vs sync=true -> 200 OK
        activityController.Request.Headers["CF-Connecting-IP"] = "198.51.100.77";
        var asyncTrack = await activityController.Track(new TrackUserActivityDto { Action = "page_view", AnonymousId = "anon-t", Path = "/" });
        Assert.IsType<AcceptedResult>(asyncTrack);
        Assert.Equal(1, ingestQueue.ApproximateCount);

        var syncTrack = await activityController.Track(new TrackUserActivityDto { Action = "page_view", AnonymousId = "anon-sync", Path = "/" }, sync: true);
        var syncOk = Assert.IsType<OkObjectResult>(syncTrack);
        var syncDto = Assert.IsType<UserActivityDto>(syncOk.Value);
        Assert.Equal("198.51.100.77", syncDto.IpAddress);
        Assert.Equal("198.51.100.x", syncDto.IpMasked);
    }

    [Fact]
    public async Task RollupService_NullsExpiredRawIps_AndDefaultsMatchWanOptimizations()
    {
        var rollupService = new ActivityRollupService(_activityDbFactory, NullLogger<ActivityRollupService>.Instance);

        var oldEvent = new UserActivity
        {
            EventId = Guid.NewGuid().ToString("D"),
            EventType = "page_view",
            Action = "page_view",
            Platform = "bazaar-azad",
            IpAddress = "5.120.42.99",
            IpMasked = "5.120.42.x",
            OccurredAtUtc = DateTime.UtcNow.AddDays(-45),
            ReceivedAtUtc = DateTime.UtcNow.AddDays(-45),
            CreatedTime = DateTime.UtcNow.AddDays(-45),
            ModifiedBy = string.Empty
        };
        var recentEvent = new UserActivity
        {
            EventId = Guid.NewGuid().ToString("D"),
            EventType = "page_view",
            Action = "page_view",
            Platform = "bazaar-azad",
            IpAddress = "198.51.100.12",
            IpMasked = "198.51.100.x",
            OccurredAtUtc = DateTime.UtcNow.AddDays(-5),
            ReceivedAtUtc = DateTime.UtcNow.AddDays(-5),
            CreatedTime = DateTime.UtcNow.AddDays(-5),
            ModifiedBy = string.Empty
        };

        _appDbContext.UserActivities.AddRange(oldEvent, recentEvent);
        await _appDbContext.SaveChangesAsync();

        var nulled = await rollupService.NullExpiredIpAddressesAsync(ipRetentionDays: 30);
        Assert.Equal(1, nulled);

        var refreshedOld = await _appDbContext.UserActivities.AsNoTracking().SingleAsync(x => x.EventId == oldEvent.EventId);
        var refreshedRecent = await _appDbContext.UserActivities.AsNoTracking().SingleAsync(x => x.EventId == recentEvent.EventId);
        Assert.Null(refreshedOld.IpAddress);
        Assert.Equal("5.120.42.x", refreshedOld.IpMasked);
        Assert.Equal("198.51.100.12", refreshedRecent.IpAddress);

        Assert.Equal(5000, ActivityIngestionWorker.DefaultFlushIntervalMs);
        Assert.Equal(300, ActivityIngestionWorker.DefaultBatchSize);
        Assert.Equal(30, ActivityRollupWorker.DefaultIpRetentionDays);
        Assert.Equal(TimeSpan.FromMinutes(2), ActivityRollupWorker.DefaultStartupDelay);
    }

    public void Dispose()
    {
        _appDbContext.Dispose();
        _connection.Dispose();
    }
}
