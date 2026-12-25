using System.Data.Common;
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
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;
using Presentation.Middleware;
using Xunit;

namespace UnitTests;

public class BackendPerformanceOptimizationTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly Mock<IImageHelper> _imageHelperMock;

    private sealed class SqliteTestAppDbContext : AppDbContext
    {
        public SqliteTestAppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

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
    }

    public BackendPerformanceOptimizationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(new DbQueryTimingInterceptor())
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        _dbContext = new SqliteTestAppDbContext(options);
        _dbContext.Database.EnsureCreated();

        _unitOfWork = new UnitOfWork(_dbContext, new Mock<IDistributedCache>().Object);

        var config = new TypeAdapterConfig();
        new ProductMappingProfile().Register(config);
        new CategoryMappingProfile().Register(config);
        new BrandMappingProfile().Register(config);
        new BannerMappingProfile().Register(config);
        new OrderMappingProfile().Register(config);
        new PaymentMappingProfile().Register(config);
        new UserMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);

        _imageHelperMock = new Mock<IImageHelper>();
        _imageHelperMock
            .Setup(x => x.NormalizeMediaPath(It.IsAny<string?>()))
            .Returns((string? url) => string.IsNullOrWhiteSpace(url) || url.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? null
                : url.Trim().Replace('\\', '/').TrimStart('/'));
        _imageHelperMock
            .Setup(x => x.GetThumbnailUrl(It.IsAny<string?>()))
            .Returns((string? url) => string.IsNullOrWhiteSpace(url)
                ? null
                : url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
                    ? url[..^5] + "_thumb.webp"
                    : url);
    }

    [Fact]
    public async Task ServerTimingMiddleware_EmitsHeader_RecordsDbQueries_AndWarnsWhenThresholdsExceeded()
    {
        var capturedLogs = new List<(LogLevel Level, string Message)>();
        var logger = new CapturingLogger<ServerTimingMiddleware>(capturedLogs);

        var fastMiddleware = new ServerTimingMiddleware(async ctx =>
        {
            await _dbContext.Categories.AsNoTracking().CountAsync();
            await _dbContext.Brands.AsNoTracking().CountAsync();
            ctx.Response.StatusCode = StatusCodes.Status200OK;
        }, logger);

        var fastContext = new DefaultHttpContext();
        var fastHeader = await InvokeWithOnStartingAsync(fastMiddleware, fastContext);

        Assert.Contains("db;dur=", fastHeader);
        Assert.Contains("2 queries", fastHeader);
        Assert.Contains("total;dur=", fastHeader);
        Assert.Empty(capturedLogs);

        // Chatty request (> 5 SQL queries) triggers a Warning log
        var chattyMiddleware = new ServerTimingMiddleware(async ctx =>
        {
            for (var i = 0; i < 6; i++)
            {
                await _dbContext.Categories.AsNoTracking().CountAsync();
            }
            ctx.Response.StatusCode = StatusCodes.Status200OK;
        }, logger);

        var chattyContext = new DefaultHttpContext();
        var chattyHeader = await InvokeWithOnStartingAsync(chattyMiddleware, chattyContext);

        Assert.Contains("6 queries", chattyHeader);
        var warning = Assert.Single(capturedLogs);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("6 SQL queries", warning.Message);
    }

    [Fact]
    public async Task GetProductDetailByIdAsync_Uses60SecondL1Ttl_And5MinuteL2Ttl()
    {
        var category = new Category { Name = "Cat", Description = "D" };
        var brand = new Brand { Name = "Brand", Description = "D" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "Cached Serum",
            Description = "Serum",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = "",
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "images/products/cached.webp", IsPrimary = true }
            },
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = "B-1",
                    SellingPrice = 100m,
                    CostPrice = 70m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow,
                    Quantity = 5,
                    Notes = ""
                }
            }
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        TimeSpan? recordedL1Ttl = null;
        var l1Store = new Dictionary<object, object?>();
        var memCacheMock = new Mock<IMemoryCache>();
        memCacheMock
            .Setup(m => m.TryGetValue(It.IsAny<object>(), out It.Ref<object?>.IsAny))
            .Returns((object key, out object? val) => l1Store.TryGetValue(key, out val));
        memCacheMock
            .Setup(m => m.CreateEntry(It.IsAny<object>()))
            .Returns((object key) =>
            {
                var entry = new Mock<ICacheEntry>();
                entry.SetupAllProperties();
                entry.SetupGet(e => e.Key).Returns(key);
                entry.Setup(e => e.Dispose()).Callback(() =>
                {
                    recordedL1Ttl = entry.Object.AbsoluteExpirationRelativeToNow;
                    l1Store[key] = entry.Object.Value;
                });
                return entry.Object;
            });

        var redisMock = new Mock<IRedisCacheService>();
        var productService = new ProductService(
            _unitOfWork,
            _mapper,
            _imageHelperMock.Object,
            homeCacheService: null,
            cacheService: redisMock.Object,
            memoryCache: memCacheMock.Object);

        var detailKey = ProductStockHelper.GetProductDetailCacheKey(product.Id);
        var dto = await productService.GetProductDetailByIdAsync((int)product.Id);

        Assert.Equal((int)product.Id, dto.Id);
        Assert.Equal(TimeSpan.FromSeconds(60), recordedL1Ttl);
        redisMock.Verify(r => r.SetCachedDataAsync(detailKey, It.IsAny<ProductDto>(), TimeSpan.FromMinutes(5)), Times.Once);

        // Evict L1 only -> simulate L2 hit -> verify L1 re-warms with 60s TTL
        l1Store.Clear();
        recordedL1Ttl = null;
        redisMock.Setup(r => r.GetCachedDataAsync<ProductDto>(detailKey)).ReturnsAsync(dto);

        var fromRedis = await productService.GetProductDetailByIdAsync((int)product.Id);
        Assert.Equal(dto.Id, fromRedis.Id);
        Assert.Equal(TimeSpan.FromSeconds(60), recordedL1Ttl);
    }

    [Fact]
    public async Task GetProductCardsPagedAsync_WithPageAndPageSize_UsesLeanProjectionAndResolvesAllStrategiesAndSkipsBase64()
    {
        var category = new Category { Name = "Perfume", Description = "D" };
        var brand = new Brand { Name = "Dior", Description = "D" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var now = DateTime.UtcNow;

        Product MakeProduct(string name, string strategy, params (decimal cost, decimal sell, int qty, int sold, int daysAgo)[] batches)
        {
            return new Product
            {
                Name = name,
                Description = "Short desc",
                CategoryId = category.Id,
                BrandId = brand.Id,
                IsActive = true,
                Status = ProductStatus.Active,
                Availability = ProductAvailability.Available,
                PricingStrategy = strategy,
                StorageLocationNote = "",
                Images = new List<ProductImage>
                {
                    new() { ImageUrl = "data:image/png;base64,AAA", IsPrimary = true },
                    new() { ImageUrl = "images/products/clean.webp", IsPrimary = false }
                },
                ContentBlocks = new List<ProductContentBlock>
                {
                    new() { ClientId = "c1", Type = "paragraph", Text = "Heavy HTML intro block", SortOrder = 0 }
                },
                Batches = batches.Select((b, idx) => new ProductInventoryBatch
                {
                    BatchNumber = $"{name}-{idx}",
                    CostPrice = b.cost,
                    SellingPrice = b.sell,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = now.AddDays(-b.daysAgo),
                    CreatedTime = now.AddDays(-b.daysAgo),
                    Quantity = b.qty,
                    SoldQuantity = b.sold,
                    Notes = "internal batch note"
                }).ToList()
            };
        }

        _dbContext.Products.AddRange(
            MakeProduct("Fifo", "fifo", (20m, 10m, 5, 0, 10), (10m, 30m, 5, 0, 1)),
            MakeProduct("Latest", "latest", (20m, 10m, 5, 0, 10), (40m, 30m, 5, 0, 1)),
            MakeProduct("Highest", "highest", (10m, 12m, 5, 0, 10), (50m, 40m, 5, 0, 1)),
            MakeProduct("Lowest", "lowest", (10m, 12m, 5, 0, 10), (50m, 40m, 5, 0, 1)),
            MakeProduct("Average", "average", (20m, 10m, 10, 0, 10), (40m, 30m, 10, 0, 1)));
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var service = new ProductService(_unitOfWork, _mapper, _imageHelperMock.Object);
        var paged = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams { Page = 1, PageSize = 10 });

        Assert.Equal(5, paged.TotalCount);
        var byName = paged.Items.ToDictionary(x => x.Name);

        foreach (var card in paged.Items)
        {
            Assert.True(card.HasIntroduction);
            Assert.Null(card.ContentBlocks);
            Assert.Null(card.IntroSummary);
            Assert.Null(card.FilterSpecs);
            Assert.Equal("images/products/clean_thumb.webp", card.CoverImage);
        }

        Assert.Equal(20m, byName["Fifo"].Price);
        Assert.Equal(10m, byName["Fifo"].DiscountPrice);
        Assert.Equal(50, byName["Fifo"].DiscountPercentage);

        Assert.Equal(40m, byName["Latest"].Price);
        Assert.Equal(30m, byName["Latest"].DiscountPrice);
        Assert.Equal(25, byName["Latest"].DiscountPercentage);

        Assert.Equal(50m, byName["Highest"].Price);
        Assert.Equal(40m, byName["Highest"].DiscountPrice);

        Assert.Equal(12m, byName["Lowest"].Price);
        Assert.Null(byName["Lowest"].DiscountPrice);

        // Weighted average cost=(20*10+40*10)/20=30, sell=(10*10+30*10)/20=20 -> 33% off
        Assert.Equal(30m, byName["Average"].Price);
        Assert.Equal(20m, byName["Average"].DiscountPrice);
        Assert.Equal(33, byName["Average"].DiscountPercentage);
    }

    [Fact]
    public async Task ListOrdersPagedAsync_FiltersProjectsAndPaginates_WithoutLoadingFullProducts()
    {
        var category = new Category { Name = "Cat", Description = "D" };
        var brand = new Brand { Name = "Brand", Description = "D" };
        var alice = new User
        {
            Id = "cust-alice",
            FirstName = "Alice",
            LastName = "Wonder",
            Username = "alice",
            Email = "alice@example.com",
            PhoneNumber = "09121111111",
            PasswordHash = "x",
            RefreshToken = "",
            ProfilePictureUrl = ""
        };
        var bob = new User
        {
            Id = "cust-bob",
            FirstName = "Bob",
            LastName = "Builder",
            Username = "bob",
            Email = "bob@example.com",
            PhoneNumber = "09122222222",
            PasswordHash = "x",
            RefreshToken = "",
            ProfilePictureUrl = ""
        };
        var tenant = new FinanceTenant { Id = "default", Code = "DEF", Name = "Default Tenant", BaseCurrency = FinanceCurrency.IRR };
        var branch = new FinanceBranch { Id = "branch-1", Code = "B1", Name = "Main", TenantId = tenant.Id };
        _dbContext.FinanceTenants.Add(tenant);
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Users.AddRange(alice, bob);
        _dbContext.FinanceBranches.Add(branch);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "Heavy Product",
            Description = new string('X', 500),
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            StorageLocationNote = ""
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();

        var baseTime = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        _dbContext.Orders.AddRange(
            new Order
            {
                Id = "ORD-1",
                CustomerId = alice.Id,
                Status = OrderStatus.Processing,
                Channel = OrderChannel.Online,
                BranchId = branch.Id,
                DiscountAmount = 10m,
                TaxAmount = 5m,
                ShippingAmount = 15m,
                CreatedTime = baseTime,
                RowVersion = Array.Empty<byte>(),
                Items = new List<OrderItem>
                {
                    new() { ProductId = product.Id, Quantity = 2m, UnitPrice = 50m }
                },
                Payments = new List<Payment>
                {
                    new() { Id = "PAY-1", Amount = 110m, Method = PaymentMethod.OnlineGateway, Status = PaymentStatus.Completed, PaymentDate = baseTime, RowVersion = Array.Empty<byte>(), TransactionId = "" }
                }
            },
            new Order
            {
                Id = "ORD-2",
                CustomerId = bob.Id,
                Status = OrderStatus.Pending,
                Channel = OrderChannel.PhysicalPos,
                BranchId = branch.Id,
                CreatedTime = baseTime.AddDays(1),
                RowVersion = Array.Empty<byte>(),
                Items = new List<OrderItem>
                {
                    new() { ProductId = product.Id, Quantity = 1m, UnitPrice = 80m },
                    new() { ProductId = product.Id, Quantity = 3m, UnitPrice = 20m }
                },
                Payments = new List<Payment>
                {
                    new() { Id = "PAY-2", Amount = 40m, Method = PaymentMethod.Cash, Status = PaymentStatus.Completed, PaymentDate = baseTime.AddDays(1), RowVersion = Array.Empty<byte>(), TransactionId = "" },
                    new() { Id = "PAY-3", Amount = 100m, Method = PaymentMethod.Card, Status = PaymentStatus.Pending, PaymentDate = baseTime.AddDays(1), RowVersion = Array.Empty<byte>(), TransactionId = "" }
                }
            },
            new Order
            {
                Id = "ORD-DELETED",
                CustomerId = alice.Id,
                Status = OrderStatus.Processing,
                Channel = OrderChannel.Online,
                IsDeleted = true,
                CreatedTime = baseTime.AddDays(2),
                RowVersion = Array.Empty<byte>()
            });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var orderService = new OrderService(
            _unitOfWork,
            new Mock<IBasketService>().Object,
            _mapper,
            new Mock<IRedisCacheService>().Object,
            new Mock<IFinanceService>().Object);

        var allPaged = await orderService.ListOrdersPagedAsync(new OrderQueryParams { Page = 1, PageSize = 10 });
        Assert.Equal(2, allPaged.TotalCount);
        Assert.Equal("ORD-2", allPaged.Items[0].Id);
        Assert.Equal("ORD-1", allPaged.Items[1].Id);

        var aliceOrder = allPaged.Items[1];
        Assert.Equal("Alice Wonder", aliceOrder.Customer);
        Assert.Equal("09121111111", aliceOrder.CustomerPhone);
        Assert.Equal("approved", aliceOrder.Status);
        Assert.Equal("online", aliceOrder.Channel);
        Assert.Equal(1, aliceOrder.ItemCount);
        Assert.Equal(2m, aliceOrder.TotalItems);
        Assert.Equal(100m, aliceOrder.Total);
        Assert.Equal(110m, aliceOrder.FinalTotal);
        Assert.Equal("paid", aliceOrder.PaymentStatus);
        Assert.Equal(110m, aliceOrder.PaidAmount);

        var bobOrder = allPaged.Items[0];
        Assert.Equal("partially_paid", bobOrder.PaymentStatus);
        Assert.Equal(2, bobOrder.ItemCount);
        Assert.Equal(4m, bobOrder.TotalItems);
        Assert.Equal(140m, bobOrder.FinalTotal);

        var filtered = await orderService.ListOrdersPagedAsync(new OrderQueryParams
        {
            Search = "0912111",
            Status = "approved",
            Channel = "online",
            BranchId = branch.Id,
            From = baseTime.Date,
            To = baseTime.Date
        });
        Assert.Single(filtered.Items);
        Assert.Equal("ORD-1", filtered.Items[0].Id);
    }

    [Fact]
    public void AppDbContextModel_ContainsAllCompositeIndexes_AndMatchesMigrationSnapshot()
    {
        var model = _dbContext.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;

        void AssertIndex(Type entityType, string[] columns, bool[]? descending = null)
        {
            var et = model.FindEntityType(entityType)!;
            var match = et.GetIndexes().FirstOrDefault(i =>
                i.Properties.Select(p => p.Name).SequenceEqual(columns));
            Assert.True(match != null, $"Missing index ({string.Join(", ", columns)}) on {entityType.Name}");
            if (descending != null)
            {
                Assert.Equal(descending, match!.IsDescending);
            }
        }

        AssertIndex(typeof(Product), ["IsDeleted", "IsActive", "CategoryId", "CreatedTime"], [false, false, false, true]);
        AssertIndex(typeof(Product), ["IsDeleted", "IsActive", "BrandId"]);
        AssertIndex(typeof(ProductImage), ["ProductId", "IsDeleted", "IsPrimary"], [false, false, true]);
        AssertIndex(typeof(ProductContentBlock), ["ProductId", "IsDeleted", "SortOrder"]);
        AssertIndex(typeof(ProductAttributeValue), ["ProductId", "IsDeleted"]);
        AssertIndex(typeof(ProductInventoryBatch), ["ProductId", "IsDeleted", "EffectiveDate"]);
        AssertIndex(typeof(ProductStock), ["ProductId", "IsDeleted", "Quantity"]);
        AssertIndex(typeof(Order), ["IsDeleted", "CreatedTime"], [false, true]);
        AssertIndex(typeof(Order), ["IsDeleted", "Status", "CreatedTime"], [false, false, true]);

        // Verify SQL Server migration snapshot is strictly up to date
        var sqlOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost;Database=SnapshotCheck;Trusted_Connection=True;")
            .Options;
        using var sqlContext = new AppDbContext(sqlOptions);
        if (sqlContext.Database.HasPendingModelChanges())
        {
            var assembly = sqlContext.GetService<IMigrationsAssembly>();
            var differ = sqlContext.GetService<IMigrationsModelDiffer>();
            var designTimeModel = sqlContext.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
            var snapshotModel = assembly.ModelSnapshot?.Model;
            var initializedSnapshot = snapshotModel is null
                ? null
                : sqlContext.GetService<IModelRuntimeInitializer>().Initialize(snapshotModel, designTime: true);
            var diffs = differ.GetDifferences(
                initializedSnapshot?.GetRelationalModel(),
                designTimeModel.GetRelationalModel());
            Assert.Fail("Pending model changes: " + string.Join("; ", diffs.Select(d => d.GetType().Name + ":" + DescribeDiff(d))));
        }
    }

    [Fact]
    public async Task ReferenceDataServices_AndHomeCache_UseL1AndL2Caching_InvalidateOnWrites_AndStripBase64()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisStore = new Dictionary<string, object>();
        var redisReads = 0;
        var redisMock = new Mock<IRedisCacheService>();

        void SetupRedis<T>()
        {
            redisMock.Setup(r => r.GetCachedDataAsync<T>(It.IsAny<string>()))
                .ReturnsAsync((string key) =>
                {
                    redisReads++;
                    return redisStore.TryGetValue(key, out var val) && val is T typed ? typed : default!;
                });
            redisMock.Setup(r => r.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<T>(), It.IsAny<TimeSpan>()))
                .Callback<string, T, TimeSpan>((key, val, _) => redisStore[key] = val!)
                .Returns(Task.CompletedTask);
        }

        redisMock.Setup(r => r.RemoveCachedDataAsync(It.IsAny<string>()))
            .Callback<string>(key => redisStore.Remove(key))
            .Returns(Task.CompletedTask);

        SetupRedis<List<CategoryDto>>();
        SetupRedis<List<CategoryDetailsDto>>();
        SetupRedis<List<BrandDto>>();
        SetupRedis<List<AttributeDefinitionDto>>();
        SetupRedis<List<CategoryAttributeDefinitionDto>>();
        SetupRedis<List<BannerDto>>();
        SetupRedis<string>();

        var homeCache = new HomeCacheService(memoryCache, redisMock.Object);
        var categoryService = new CategoryService(_unitOfWork, new Mock<ICurrentUserService>().Object, _mapper, _imageHelperMock.Object, null, null, memoryCache, redisMock.Object, homeCache);
        var brandService = new BrandService(_unitOfWork, _mapper, _imageHelperMock.Object, memoryCache, redisMock.Object, homeCache);
        var attrDefService = new AttributeDefinitionService(_unitOfWork, memoryCache, redisMock.Object);
        var catAttrService = new CategoryAttributeService(_unitOfWork, _mapper, memoryCache, redisMock.Object);
        var bannerService = new BannerService(_unitOfWork, _mapper, _imageHelperMock.Object, memoryCache, redisMock.Object, homeCache);

        _dbContext.Categories.Add(new Category { Id = 1, Name = "Tech", Description = "Tech", ImageUrl = "data:image/png;base64,BAD" });
        _dbContext.Brands.Add(new Brand { Id = 1, Name = "Acme", Description = "Acme", ImageUrl = "data:image/png;base64,BAD" });
        _dbContext.AttributeDefinitions.Add(new AttributeDefinition { Id = 1, Code = "color", Name = "Color", DataType = AttributeDataType.String });
        _dbContext.CategoryAttributeDefinitions.Add(new CategoryAttributeDefinition { Id = 1, CategoryId = 1, AttributeDefinitionId = 1 });
        _dbContext.BannerPlacement.Add(new BannerPlacement { Id = 1, Name = "Home Top", Code = BannerPageCode.HOME_TOP });
        _dbContext.Banners.Add(new Banner
        {
            Id = 1,
            Name = "Hero",
            ImageUrl = "images/banners/hero.webp",
            IsActive = true,
            BannerPlacementMaps = new List<BannerPlacementMap> { new() { BannerId = 1, PlacementId = 1 } }
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        // Populate caches and verify base64 stripping
        var cats = (await categoryService.GetAllCategoriesAsync()).ToList();
        Assert.Equal(string.Empty, cats[0].Image);
        Assert.Empty((await categoryService.SearchCategoriesByNameAsync("Tech")).Single().Image);

        var brands = (await brandService.GetAllBrandsAsync()).ToList();
        Assert.Null(brands[0].Logo);
        Assert.Null((await brandService.SearchBrandsByNameAsync("Acme")).Single().Logo);

        var attrs = (await attrDefService.GetAllAsync()).ToList();
        Assert.Single(attrs);

        var catAttrs = (await catAttrService.GetCategoryAttributeDefinitionsAsync(1)).ToList();
        Assert.Single(catAttrs);

        var banners = (await bannerService.GetByPlacementAsync(BannerPageCode.HOME_TOP)).ToList();
        Assert.Single(banners);

        await homeCache.SetAsync("desktop", "home-data");
        Assert.Equal("home-data", await homeCache.GetAsync<string>("desktop"));

        // Warm L1 hits should NOT query Redis again
        var readsBefore = redisReads;
        await categoryService.GetAllCategoriesAsync();
        await brandService.GetAllBrandsAsync();
        await attrDefService.GetAllAsync();
        await catAttrService.GetCategoryAttributeDefinitionsAsync(1);
        await bannerService.GetByPlacementAsync(BannerPageCode.HOME_TOP);
        await homeCache.GetAsync<string>("desktop");
        Assert.Equal(readsBefore, redisReads);

        // Mutations invalidate L1 + L2 caches cleanly
        await categoryService.UpdateCategoryAsync(new CategoryDto { Id = 1, Name = "Tech Updated", Description = "Tech" });
        Assert.False(memoryCache.TryGetValue(ReferenceCacheKeys.CategoriesAll, out _));
        Assert.False(redisStore.ContainsKey(ReferenceCacheKeys.CategoriesAll));
        Assert.False(memoryCache.TryGetValue(HomeCacheService.DesktopCacheKey, out _));

        await brandService.UpdateBrandAsync(new BrandUpdateDto { Id = 1, Name = "Acme Updated", Description = "Acme" });
        Assert.False(memoryCache.TryGetValue(ReferenceCacheKeys.BrandsAll, out _));
        Assert.False(redisStore.ContainsKey(ReferenceCacheKeys.BrandsAll));

        var oldVersion = memoryCache.Get<string>(ReferenceCacheKeys.CategoryAttributeDefinitionsVersion);
        await attrDefService.UpdateAsync(1, new UpsertAttributeDefinitionDto { Code = "color", Name = "Colour", DataType = AttributeDataType.String });
        Assert.False(memoryCache.TryGetValue(ReferenceCacheKeys.AttributeDefinitionsAll, out _));
        Assert.NotEqual(oldVersion, memoryCache.Get<string>(ReferenceCacheKeys.CategoryAttributeDefinitionsVersion));

        await bannerService.UpdateStatusAsync(1, isActive: false);
        Assert.False(memoryCache.TryGetValue(ReferenceCacheKeys.BannersByPlacement(BannerPageCode.HOME_TOP), out _));
        Assert.False(redisStore.ContainsKey(ReferenceCacheKeys.BannersByPlacement(BannerPageCode.HOME_TOP)));
    }

    [Fact]
    public void NormalizeSqlConnectionString_EnforcesPoolingDefaults_AndPreservesHigherLimits()
    {
        var raw = "Server=db.example.com,1433;Initial Catalog=Shop;User Id=app;Password=secret;";
        var normalized = DependencyInjection.NormalizeSqlConnectionString(raw);
        var builder = new SqlConnectionStringBuilder(normalized);

        Assert.True(builder.Pooling);
        Assert.Equal(5, builder.MinPoolSize);
        Assert.Equal(100, builder.MaxPoolSize);
        Assert.Equal("Shop", builder.InitialCatalog);

        var custom = "Server=db.example.com;Pooling=true;Min Pool Size=12;Max Pool Size=250;";
        var customBuilder = new SqlConnectionStringBuilder(DependencyInjection.NormalizeSqlConnectionString(custom));
        Assert.True(customBuilder.Pooling);
        Assert.Equal(12, customBuilder.MinPoolSize);
        Assert.Equal(250, customBuilder.MaxPoolSize);

        Assert.Equal("not a valid connection string", DependencyInjection.NormalizeSqlConnectionString("not a valid connection string"));
    }

    private static string DescribeDiff(Microsoft.EntityFrameworkCore.Migrations.Operations.MigrationOperation op) => op switch
    {
        Microsoft.EntityFrameworkCore.Migrations.Operations.CreateIndexOperation ci => $"{ci.Table}.{ci.Name}({string.Join(",", ci.Columns)})",
        Microsoft.EntityFrameworkCore.Migrations.Operations.DropIndexOperation di => $"{di.Table}.{di.Name}",
        Microsoft.EntityFrameworkCore.Migrations.Operations.AlterColumnOperation ac => $"{ac.Table}.{ac.Name}",
        Microsoft.EntityFrameworkCore.Migrations.Operations.AddColumnOperation add => $"{add.Table}.{add.Name}",
        Microsoft.EntityFrameworkCore.Migrations.Operations.DropColumnOperation drop => $"{drop.Table}.{drop.Name}",
        Microsoft.EntityFrameworkCore.Migrations.Operations.TableOperation t => t.Name,
        _ => op.ToString() ?? op.GetType().Name
    };

    private static async Task<string> InvokeWithOnStartingAsync(ServerTimingMiddleware middleware, HttpContext context)
    {
        var callbacks = new List<Func<object, Task>>();
        var responseFeature = new TestHttpResponseFeature();
        context.Features.Set<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>(responseFeature);

        await middleware.InvokeAsync(context);
        await responseFeature.FireOnStartingAsync();
        return context.Response.Headers["Server-Timing"].ToString();
    }

    private sealed class TestHttpResponseFeature : Microsoft.AspNetCore.Http.Features.IHttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _onStarting = new();

        public int StatusCode { get; set; } = StatusCodes.Status200OK;
        public string? ReasonPhrase { get; set; }
        public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
        public Stream Body { get; set; } = new MemoryStream();
        public bool HasStarted { get; private set; }

        public void OnCompleted(Func<object, Task> callback, object state) { }

        public void OnStarting(Func<object, Task> callback, object state)
        {
            _onStarting.Add((callback, state));
        }

        public async Task FireOnStartingAsync()
        {
            HasStarted = true;
            for (var i = _onStarting.Count - 1; i >= 0; i--)
            {
                await _onStarting[i].Callback(_onStarting[i].State);
            }
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<(LogLevel Level, string Message)> _entries;

        public CapturingLogger(List<(LogLevel Level, string Message)> entries) => _entries = entries;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            _entries.Add((logLevel, formatter(state, exception)));
        }
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
