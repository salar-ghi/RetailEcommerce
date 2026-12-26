using System.Reflection;
using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain;
using Domain.Entities;
using Domain.Enums;
using Infrastructure;
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Diagnostics;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Presentation.Controllers;
using Presentation.Middleware;
using StackExchange.Redis;
using Xunit;

namespace UnitTests;

public class StartupOptimizationAndDbTelemetryTests : IDisposable
{
    private readonly SqliteConnection _connection;

    private sealed class SqliteTestAppDbContext : AppDbContext
    {
        public SqliteTestAppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            AdaptModelForSqlite(modelBuilder);
        }
    }

    private sealed class SqliteTestActivityDbContext : ActivityDbContext
    {
        public SqliteTestActivityDbContext(DbContextOptions<ActivityDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            AdaptModelForSqlite(modelBuilder);
        }
    }

    private static void AdaptModelForSqlite(ModelBuilder modelBuilder)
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

    public StartupOptimizationAndDbTelemetryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
    }

    public void Dispose()
    {
        _connection.Dispose();
    }

    [Fact]
    public void SqlServerModel_HasZeroPendingChanges_No20601SentinelWarnings_AndHasExpiredReservationIndexes()
    {
        var captured = new List<(LogLevel Level, EventId EventId, string Message)>();
        using var loggerFactory = LoggerFactory.Create(builder =>
            builder.AddProvider(new CapturingLoggerProvider(captured)));

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=RetailEcommerceDesignVerify;Trusted_Connection=True;")
            .UseLoggerFactory(loggerFactory)
            .EnableSensitiveDataLogging(false)
            .Options;

        using var db = new AppDbContext(options);
        var model = db.Model;

        // Assert zero Model.Validation[20601] sentinel warnings
        Assert.DoesNotContain(captured, log => log.EventId.Id == 20601);

        // Assert zero pending migrations/model changes
        if (db.Database.HasPendingModelChanges())
        {
            var assembly = db.GetService<IMigrationsAssembly>();
            var differ = db.GetService<IMigrationsModelDiffer>();
            var designTimeModel = db.GetService<IDesignTimeModel>().Model;
            var snapshotModel = assembly.ModelSnapshot?.Model;
            var initializedSnapshot = snapshotModel is null
                ? null
                : db.GetService<IModelRuntimeInitializer>().Initialize(snapshotModel, designTime: true);
            var diffs = differ.GetDifferences(
                initializedSnapshot?.GetRelationalModel(),
                designTimeModel.GetRelationalModel());
            var details = diffs.Select(d => d switch
            {
                DropIndexOperation di => $"DropIndex({di.Table}.{di.Name})",
                CreateIndexOperation ci => $"CreateIndex({ci.Table}.{ci.Name})",
                _ => d.GetType().Name
            });
            Assert.Fail("Pending model changes: " + string.Join("; ", details));
        }

        // Assert composite indexes exist on Payments and Orders
        var designModel = db.GetService<IDesignTimeModel>().Model;

        var paymentEntity = designModel.FindEntityType(typeof(Payment))!;
        var paymentIndex = paymentEntity.GetIndexes().FirstOrDefault(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "OrderId", "Status", "ExpiresAt" }));
        Assert.NotNull(paymentIndex);
        Assert.Equal("[IsDeleted] = 0", paymentIndex!.GetFilter());

        var orderEntity = designModel.FindEntityType(typeof(Domain.Entities.Order))!;
        var orderIndex = orderEntity.GetIndexes().FirstOrDefault(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "Status", "IsDeleted" }));
        Assert.NotNull(orderIndex);
    }

    [Fact]
    public async Task UserRepository_AndDatabaseSeeder_EmitZero20504MultipleCollectionWarnings()
    {
        var captured = new List<(LogLevel Level, EventId EventId, string Message)>();
        using var loggerFactory = LoggerFactory.Create(builder =>
            builder.AddProvider(new CapturingLoggerProvider(captured)));

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .UseLoggerFactory(loggerFactory)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using var db = new SqliteTestAppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var seeder = new DatabaseSeeder(db, new PasswordHasher());
        await seeder.SyncRolesAndAdminUserAsync();

        var userRepo = new UserRepository(db);
        var users = await userRepo.GetAllWithRolesAsync();
        Assert.NotEmpty(users);

        var firstUser = users.First();
        _ = await userRepo.GetByIdWithPermissionsAsync(firstUser.Id);
        _ = await userRepo.GetByIdWithProfileAsync(firstUser.Id);
        _ = await userRepo.GetByPhonenumberWithRolesAsync(firstUser.PhoneNumber);

        Assert.DoesNotContain(
            captured,
            entry => entry.EventId.Id == RelationalEventId.MultipleCollectionIncludeWarning.Id);
    }

    [Fact]
    public async Task DatabaseSeeder_CategoryAndPlacementSeed_AreBatchedAndIdempotentOnRestart()
    {
        var telemetryStore = new DbTelemetryStore();
        var interceptor = new DbTelemetryInterceptor(telemetryStore);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptor)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using var db = new SqliteTestAppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var seeder = new DatabaseSeeder(db, new PasswordHasher());

        // Invoke private SeedCategoriesAsync and SeedBannerPlacementsAsync for first cold seed
        var seedCats = typeof(DatabaseSeeder).GetMethod("SeedCategoriesAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var seedPlacements = typeof(DatabaseSeeder).GetMethod("SeedBannerPlacementsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        await (Task)seedCats.Invoke(seeder, null)!;
        await (Task)seedPlacements.Invoke(seeder, null)!;

        var categoryCount = await db.Categories.CountAsync();
        var placementCount = await db.BannerPlacement.CountAsync();
        Assert.Equal(17, categoryCount);
        Assert.Equal(Enum.GetValues<BannerPageCode>().Length, placementCount);

        // Second run (steady-state already-seeded DB) must execute minimal SELECTs and ZERO writes
        telemetryStore.Reset();

        await (Task)seedCats.Invoke(seeder, null)!;
        await (Task)seedPlacements.Invoke(seeder, null)!;

        var snapshot = telemetryStore.GetSnapshot();
        Assert.Equal(2, snapshot.TotalQueriesTracked); // 1 SELECT Categories + 1 SELECT BannerPlacement
    }

    [Fact]
    public async Task FinanceDefaultsAndPlacementSync_FastPathGuards_SkipDbAfterInitialVerification()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"fast-guard-{Guid.NewGuid():N}.db");
        try
        {
            var telemetryStore = new DbTelemetryStore();
            var interceptor = new DbTelemetryInterceptor(telemetryStore);

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbFile}")
                .AddInterceptors(interceptor)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .Options;

            await using var db = new SqliteTestAppDbContext(options);
            await db.Database.EnsureCreatedAsync();

            var unitOfWork = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
            var financeService = new FinanceService(unitOfWork);

            await financeService.EnsureDefaultsAsync();
            telemetryStore.Reset();

            // Subsequent runtime call hits fast in-memory guard with ZERO SQL queries
            await financeService.EnsureDefaultsAsync();
            Assert.Equal(0, telemetryStore.GetSnapshot().TotalQueriesTracked);

            BannerPlacementService.ResetSyncGuardForTesting();
            var mapper = new Mock<IMapper>();
            var placementService = new BannerPlacementService(unitOfWork, mapper.Object);

            // Cold run syncs missing enum placements
            await placementService.SyncPlacementsWithEnumAsync();
            Assert.Equal(Enum.GetValues<BannerPageCode>().Length, await db.BannerPlacement.CountAsync());

            // Second call returns in 0ms with 0 SQL queries
            telemetryStore.Reset();
            await placementService.SyncPlacementsWithEnumAsync();
            Assert.Equal(0, telemetryStore.GetSnapshot().TotalQueriesTracked);
        }
        finally
        {
            BannerPlacementService.ResetSyncGuardForTesting();
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile))
            {
                File.Delete(dbFile);
            }
        }
    }

    [Fact]
    public async Task DatabaseSeederHostedService_SkipsMediaMigrationByDefault()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using var db = new SqliteTestAppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var telemetryStore = new DbTelemetryStore();
        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(e => e.ContentRootPath).Returns(Path.GetTempPath());
        envMock.Setup(e => e.WebRootPath).Returns(Path.Combine(Path.GetTempPath(), "wwwroot-unused"));

        var imageHelperMock = new Mock<IImageHelper>();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MediaMigration:RunOnStartup"] = "false"
            })
            .Build();

        var mediaMigration = new MediaStorageMigrationService(
            db,
            imageHelperMock.Object,
            envMock.Object,
            NullLogger<MediaStorageMigrationService>.Instance,
            config);

        Assert.False(mediaMigration.IsRunOnStartupEnabled);

        var services = new ServiceCollection();
        services.AddSingleton(db as AppDbContext);
        services.AddSingleton(new DatabaseSeeder(db, new PasswordHasher()));
        services.AddSingleton(mediaMigration);
        await using var sp = services.BuildServiceProvider();

        // Add a dummy banner to ensure MediaStorageMigrationService didn't touch banners/images
        db.Banners.Add(new Banner { Name = "B", ImageUrl = "data:image/png;base64,AAAA", IsActive = true });
        await db.SaveChangesAsync();

        var hostedService = new DatabaseSeederHostedService(
            sp.GetRequiredService<IServiceScopeFactory>() is var _ ? sp : sp,
            NullLogger<DatabaseSeederHostedService>.Instance,
            config);

        // Hosted service should skip MediaStorageMigrationService when RunOnStartup is false
        var method = typeof(DatabaseSeederHostedService).GetMethod("StartAsync")!;
        Assert.NotNull(method);
        await hostedService.StartAsync(CancellationToken.None);

        imageHelperMock.Verify(x => x.TrySaveLegacyBase64ImageAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ReleaseExpiredReservations_ReturnsZeroWithSingleLightweightQuery_AndWorkerUses30sDelay()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), ExpiredOrderReservationWorker.InitialStartupDelay);

        var sqlCommands = new List<string>();
        var recorder = new SqlCaptureInterceptor(sqlCommands);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(recorder)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using var db = new SqliteTestAppDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
        var orderService = new OrderService(
            uow,
            new Mock<IBasketService>().Object,
            new Mock<IMapper>().Object,
            new Mock<IRedisCacheService>().Object,
            new FinanceService(uow));

        sqlCommands.Clear();
        var released = await orderService.ReleaseExpiredReservationsAsync(CancellationToken.None);

        Assert.Equal(0, released);
        var query = Assert.Single(sqlCommands);
        Assert.DoesNotContain("ShippingAddress", query);
    }

    [Fact]
    public void DbTelemetryStore_ComputesPercentiles_RedactsSql_CapsTopLists_AndNormalizesEndpoints()
    {
        var store = new DbTelemetryStore();

        for (var i = 1; i <= 1200; i++)
        {
            store.RecordCommand(
                $"SELECT * FROM [Products] WHERE [Name] = N'پاک کردن'' {i}' AND [Price] > {i * 10} AND [Id] IN (1, 2, 3, 4)",
                durationMs: i % 100 == 0 ? 450d : (i % 10) + 1,
                isError: i % 200 == 0,
                httpMethod: "GET",
                endpointPath: $"/api/Product/products/{i}/detail");
        }

        for (var i = 1; i <= 30; i++)
        {
            store.RecordCommand($"SELECT * FROM [Custom_{i}] WHERE [Code] = 'secret_{i}'", durationMs: 400d + i, isError: false, "POST", $"/api/orders/{i}");
            store.RecordHttpRequest("GET", $"/api/catalog-item-{i}/detail", queryCount: i, dbDurationMs: i * 5.5d, totalRequestDurationMs: i * 7d);
        }

        store.RecordHttpRequest("GET", "/api/Product/products/101/detail", queryCount: 40, dbDurationMs: 200d, totalRequestDurationMs: 230d);
        store.RecordHttpRequest("GET", "/api/Product/products/202/detail", queryCount: 80, dbDurationMs: 400d, totalRequestDurationMs: 455d);

        var snapshot = store.GetSnapshot();

        Assert.Equal(1230, snapshot.TotalQueriesTracked);
        Assert.Equal(DbTelemetryStore.RingBufferCapacity, snapshot.BufferedQueryCount);
        Assert.Equal(6, snapshot.TotalErrorCount);
        Assert.True(snapshot.P50Ms > 0);
        Assert.True(snapshot.P95Ms >= snapshot.P50Ms);
        Assert.True(snapshot.P99Ms >= snapshot.P95Ms);
        Assert.Equal(25, snapshot.TopSlowQueries.Count);
        Assert.True(snapshot.TopSlowQueries[0].DurationMs >= snapshot.TopSlowQueries[^1].DurationMs);
        Assert.DoesNotContain(snapshot.TopSlowQueries, q => q.NormalizedSql.Contains("secret", StringComparison.Ordinal));
        Assert.Contains(snapshot.TopSlowQueries, q => q.NormalizedSql.Contains("?"));
        Assert.Equal(20, snapshot.BusiestEndpointsByQueryCount.Count);

        var aggregatedEndpoint = snapshot.BusiestEndpointsByQueryCount
            .FirstOrDefault(e => e.Endpoint == "GET /api/Product/products/{id}/detail");
        Assert.NotNull(aggregatedEndpoint);
        Assert.Equal(2, aggregatedEndpoint!.RequestCount);
        Assert.Equal(60.0, aggregatedEndpoint.AvgQueryCount);

        store.Reset();
        var resetSnapshot = store.GetSnapshot();
        Assert.Equal(0, resetSnapshot.TotalQueriesTracked);
        Assert.Equal(0, resetSnapshot.BufferedQueryCount);
        Assert.Empty(resetSnapshot.TopSlowQueries);
        Assert.Empty(resetSnapshot.BusiestEndpointsByQueryCount);
    }

    [Fact]
    public void DependencyInjection_RegistersDbTelemetryInterceptor_OnBothAppDbContextAndActivityDbContext()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Server=(localdb)\\mssqllocaldb;Database=TestDi;Trusted_Connection=True;"
            })
            .Build();

        services.AddLogging();
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService>(_ => new Mock<ICurrentUserService>().Object);
        services.AddScoped<AuditInterceptor>();
        services.AddApplicationServices(config);

        using var sp = services.BuildServiceProvider();
        using var scope = sp.CreateScope();

        var telemetryStore = sp.GetRequiredService<DbTelemetryStore>();
        var telemetryInterceptor = sp.GetRequiredService<DbTelemetryInterceptor>();
        Assert.NotNull(telemetryStore);
        Assert.NotNull(telemetryInterceptor);

        // Verify singleton RedisCacheService shares IRedisCacheService instance
        Assert.Same(sp.GetRequiredService<RedisCacheService>(), sp.GetRequiredService<IRedisCacheService>());

        var appDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var appInterceptors = appDb.GetService<IDbContextOptions>()
            .FindExtension<CoreOptionsExtension>()?.Interceptors;
        Assert.NotNull(appInterceptors);
        Assert.Contains(appInterceptors!, i => ReferenceEquals(i, telemetryInterceptor));

        var activityFactory = sp.GetRequiredService<IDbContextFactory<ActivityDbContext>>();
        using var activityDb = activityFactory.CreateDbContext();
        var activityInterceptors = activityDb.GetService<IDbContextOptions>()
            .FindExtension<CoreOptionsExtension>()?.Interceptors;
        Assert.NotNull(activityInterceptors);
        Assert.Contains(activityInterceptors!, i => ReferenceEquals(i, telemetryInterceptor));
    }

    [Fact]
    public async Task DbServerTimingMiddleware_InterceptorAndDiagnosticsController_WorkEndToEnd()
    {
        var telemetryStore = new DbTelemetryStore();
        var logged = new List<(LogLevel Level, EventId EventId, string Message)>();
        using var loggerFactory = LoggerFactory.Create(b => b.AddProvider(new CapturingLoggerProvider(logged)));

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Diagnostics:SlowQueryThresholdMs"] = "25"
            })
            .Build();

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = "GET";
        httpContext.Request.Path = "/api/Product/products/42/detail";
        var httpAccessor = new HttpContextAccessor { HttpContext = httpContext };

        var interceptor = new DbTelemetryInterceptor(
            telemetryStore,
            httpAccessor,
            config,
            loggerFactory.CreateLogger<DbTelemetryInterceptor>());

        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptor)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using var db = new SqliteTestAppDbContext(dbOptions);
        await db.Database.EnsureCreatedAsync();

        string? capturedServerTiming = null;
        var middleware = new DbServerTimingMiddleware(
            async ctx =>
            {
                _ = await db.Categories.CountAsync();
                _ = await db.Brands.CountAsync();
                ctx.Response.StatusCode = StatusCodes.Status200OK;
            },
            loggerFactory.CreateLogger<DbServerTimingMiddleware>(),
            telemetryStore);

        Func<Task>? onStartingCallback = null;
        var responseFeature = new TestResponseFeature(cb => onStartingCallback = cb);
        httpContext.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>(responseFeature);

        await middleware.InvokeAsync(httpContext);
        if (onStartingCallback != null)
        {
            await onStartingCallback();
        }

        capturedServerTiming = httpContext.Response.Headers["Server-Timing"].ToString();
        Assert.Contains("db;dur=", capturedServerTiming);
        Assert.Contains("2 queries", capturedServerTiming);
        Assert.Contains("total;dur=", capturedServerTiming);
        Assert.IsType<RequestDbTimingMetrics>(httpContext.Items[DbTelemetryInterceptor.HttpContextMetricsKey]);

        // Verify slow-query warning when command execution exceeds threshold (25 ms) via real Stopwatch timing
        var delayInterceptor = new SimulatedDelayInterceptor(TimeSpan.FromMilliseconds(40));
        var slowDbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptor, delayInterceptor)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using var slowDb = new SqliteTestAppDbContext(slowDbOptions);
        _ = await slowDb.Categories.Where(c => c.Name == "sensitive-token").CountAsync();

        Assert.Contains(logged, l => l.Level == LogLevel.Warning && l.Message.Contains("Slow SQL query detected"));

        // Verify DiagnosticsController authorization attribute & endpoint responses
        var authAttr = typeof(DiagnosticsController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authAttr);
        Assert.Equal("Admin,Developer", authAttr!.Roles);

        var memDistCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var controllerMem = new DiagnosticsController(db, telemetryStore, memDistCache, config);
        var metricsResult = await controllerMem.GetDbMetrics(CancellationToken.None);
        var okResult = Assert.IsType<OkObjectResult>(metricsResult.Result);
        var dto = Assert.IsType<DbMetricsResponseDto>(okResult.Value);

        Assert.Equal(5, dto.SampleRttMs.Count);
        Assert.Equal("memory fallback", dto.RedisStatus);
        Assert.Equal(25d, dto.SlowQueryThresholdMs);
        Assert.True(dto.SlowQueryCount >= 1);
        Assert.NotEmpty(dto.BusiestEndpointsByQueryCount);

        // Verify connected vs circuit-open Redis reporting
        var failingCache = new Mock<IDistributedCache>();
        failingCache
            .Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RedisConnectionException(ConnectionFailureType.UnableToConnect, "down"));
        var redisService = new RedisCacheService(failingCache.Object, NullLogger<RedisCacheService>.Instance);

        var controllerConnected = new DiagnosticsController(db, telemetryStore, failingCache.Object, config, redisService);
        var connectedDto = Assert.IsType<DbMetricsResponseDto>(
            Assert.IsType<OkObjectResult>((await controllerConnected.GetDbMetrics(CancellationToken.None)).Result).Value);
        Assert.Equal("connected", connectedDto.RedisStatus);

        _ = await redisService.GetCachedDataAsync<string>("trigger-circuit");
        Assert.True(redisService.IsCircuitOpen);

        var circuitDto = Assert.IsType<DbMetricsResponseDto>(
            Assert.IsType<OkObjectResult>((await controllerConnected.GetDbMetrics(CancellationToken.None)).Result).Value);
        Assert.Equal("circuit-open", circuitDto.RedisStatus);

        // Reset endpoint clears store
        _ = controllerConnected.ResetDbMetrics();
        Assert.Equal(0, telemetryStore.GetSnapshot().TotalQueriesTracked);
    }

    private sealed class SimulatedDelayInterceptor : DbCommandInterceptor
    {
        private readonly TimeSpan _delay;

        public SimulatedDelayInterceptor(TimeSpan delay) => _delay = delay;

        public override InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result)
        {
            Thread.Sleep(_delay);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override async ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(_delay, cancellationToken);
            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        private readonly List<string> _commands;

        public SqlCaptureInterceptor(List<string> commands) => _commands = commands;

        public override InterceptionResult<System.Data.Common.DbDataReader> ReaderExecuting(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result)
        {
            _commands.Add(command.CommandText);
            return base.ReaderExecuting(command, eventData, result);
        }

        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command,
            CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            _commands.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<(LogLevel Level, EventId EventId, string Message)> _entries;

        public CapturingLoggerProvider(List<(LogLevel Level, EventId EventId, string Message)> entries) =>
            _entries = entries;

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(_entries);
        public void Dispose() { }

        private sealed class CapturingLogger : ILogger
        {
            private readonly List<(LogLevel Level, EventId EventId, string Message)> _entries;
            public CapturingLogger(List<(LogLevel Level, EventId EventId, string Message)> entries) => _entries = entries;
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                _entries.Add((logLevel, eventId, formatter(state, exception)));

            private sealed class NullScope : IDisposable
            {
                public static readonly NullScope Instance = new();
                public void Dispose() { }
            }
        }
    }

    private sealed class TestResponseFeature : Microsoft.AspNetCore.Http.Features.IHttpResponseFeature
    {
        private readonly Action<Func<Task>> _registerOnStarting;

        public TestResponseFeature(Action<Func<Task>> registerOnStarting)
        {
            _registerOnStarting = registerOnStarting;
        }

        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = Stream.Null;
        public bool HasStarted => false;

        public void OnStarting(Func<object, Task> callback, object state) =>
            _registerOnStarting(() => callback(state));

        public void OnCompleted(Func<object, Task> callback, object state) { }
    }
}
