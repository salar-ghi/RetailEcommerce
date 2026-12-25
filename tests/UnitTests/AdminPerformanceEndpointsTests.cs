using System.Security.Claims;
using System.Text.Json;
using Application.Common;
using Application.Common.Json;
using Application.Configuration;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Moq;
using Presentation.Controllers;
using Presentation.Helpers;
using Xunit;

namespace UnitTests;

public class AdminPerformanceEndpointsTests : IDisposable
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

    public AdminPerformanceEndpointsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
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
        new PromotionMappingProfile().Register(config);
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
    public async Task ListOrdersPagedAsync_ReturnsChannelCounts_SearchesItemProductName_SupportsPageIndexAndMaxCap()
    {
        var category = new Category { Name = "Electronics", Description = "Tech" };
        var brand = new Brand { Name = "Sony", Description = "Tech" };
        var alice = new User
        {
            Id = "u-alice",
            FirstName = "Alice",
            LastName = "Smith",
            Username = "alice",
            Email = "alice@test.local",
            PhoneNumber = "09120001111",
            PasswordHash = "h",
            RefreshToken = "",
            ProfilePictureUrl = ""
        };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Users.Add(alice);
        await _dbContext.SaveChangesAsync();

        var headphones = new Product { Name = "WH-1000XM5 Headphones", Description = "Audio", CategoryId = category.Id, BrandId = brand.Id, IsActive = true, StorageLocationNote = "" };
        var camera = new Product { Name = "Alpha Camera", Description = "Photo", CategoryId = category.Id, BrandId = brand.Id, IsActive = true, StorageLocationNote = "" };
        _dbContext.Products.AddRange(headphones, camera);
        await _dbContext.SaveChangesAsync();

        var now = DateTime.UtcNow;
        _dbContext.Orders.AddRange(
            MakeOrder("O-ONLINE", alice.Id, OrderStatus.Processing, OrderChannel.Online, OrderSource.Storefront, now.AddHours(-1), headphones.Id, 1, 500m),
            MakeOrder("O-POS", alice.Id, OrderStatus.Delivered, OrderChannel.PhysicalPos, OrderSource.AdminManual, now.AddHours(-2), camera.Id, 2, 1000m),
            MakeOrder("O-PHONE", alice.Id, OrderStatus.Pending, OrderChannel.Phone, OrderSource.AdminManual, now.AddHours(-3), camera.Id, 1, 1000m),
            MakeOrder("O-MARKET", alice.Id, OrderStatus.Shipped, OrderChannel.Marketplace, OrderSource.Storefront, now.AddHours(-4), headphones.Id, 1, 500m));
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var service = CreateOrderService();

        var pageResult = await service.ListOrdersPagedAsync(new OrderQueryParams { PageIndex = 2, PageSize = 250 });
        Assert.Equal(2, pageResult.Page);
        Assert.Equal(100, pageResult.PageSize); // clamped to max 100
        Assert.Equal(4, pageResult.TotalCount);
        Assert.Equal(1, pageResult.TotalPages);
        Assert.Equal(4, pageResult.ChannelCounts.All);
        Assert.Equal(1, pageResult.ChannelCounts.Online);
        Assert.Equal(1, pageResult.ChannelCounts.PhysicalPos);
        Assert.Equal(1, pageResult.ChannelCounts.Phone);
        Assert.Equal(1, pageResult.ChannelCounts.Marketplace);
        Assert.Equal(2, pageResult.ChannelCounts.Panel);

        // Search by item product name
        var byProduct = await service.ListOrdersPagedAsync(new OrderQueryParams { Search = "xm5" });
        Assert.Equal(2, byProduct.TotalCount);
        Assert.Equal(2, byProduct.ChannelCounts.All);
        Assert.Equal(1, byProduct.ChannelCounts.Online);
        Assert.Equal(1, byProduct.ChannelCounts.Marketplace);

        // Filter by channel=panel
        var panelOnly = await service.ListOrdersPagedAsync(new OrderQueryParams { Channel = "panel" });
        Assert.Equal(2, panelOnly.TotalCount);
        Assert.All(panelOnly.Items, item => Assert.Equal("admin_manual", item.Source));
    }

    [Fact]
    public async Task GetProductCardsPagedAsync_SupportsAllAdminFiltersSortByAndHealthFacets_WithoutContentBlocks()
    {
        var root = new Category { Name = "Electronics", Description = "Root" };
        _dbContext.Categories.Add(root);
        await _dbContext.SaveChangesAsync();
        var child = new Category { Name = "Headphones", Description = "Child", ParentId = root.Id };
        var brandA = new Brand { Name = "Sony", Description = "A" };
        var brandB = new Brand { Name = "Bose", Description = "B" };
        var reviewer = new User { Id = "u-r", FirstName = "Rev", LastName = "User", Username = "rev", Email = "rev@test.local", PhoneNumber = "09120009999", PasswordHash = "h", RefreshToken = "", ProfilePictureUrl = "" };
        _dbContext.Categories.Add(child);
        _dbContext.Brands.AddRange(brandA, brandB);
        _dbContext.Users.Add(reviewer);
        await _dbContext.SaveChangesAsync();

        var p1 = CreateRichProduct("Alpha Buds", child.Id, brandA.Id, 100m, qty: 20, active: true, rating: 5, reviewerUserId: reviewer.Id);
        var p2 = CreateRichProduct("Beta Cans", child.Id, brandB.Id, 300m, qty: 4, active: true, rating: 3, reviewerUserId: reviewer.Id);
        var p3 = CreateRichProduct("Gamma Speaker", root.Id, brandA.Id, 500m, qty: 0, active: true, rating: 4, reviewerUserId: reviewer.Id);
        var p4 = CreateRichProduct("Delta Archived", root.Id, brandB.Id, 50m, qty: 5, active: false, rating: 1, reviewerUserId: reviewer.Id);
        _dbContext.Products.AddRange(p1, p2, p3, p4);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var service = new ProductService(_unitOfWork, _mapper, _imageHelperMock.Object);

        // Descendant category + facets + lean projection (no content blocks)
        var allActive = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams
        {
            CategoryId = root.Id,
            PageIndex = 1,
            PageSize = 500,
            SortBy = "price_desc"
        });
        Assert.Equal(100, allActive.PageSize);
        Assert.Equal(3, allActive.TotalCount);
        Assert.Equal(1, allActive.LowStockCount);
        Assert.Equal(1, allActive.OutOfStockCount);
        Assert.Equal(new[] { "Gamma Speaker", "Beta Cans", "Alpha Buds" }, allActive.Items.Select(x => x.Name).ToArray());
        Assert.All(allActive.Items, card => Assert.Null(card.ContentBlocks));

        // Brand slug/name + price filter
        var filteredBrandPrice = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams
        {
            Brands = "sony,bose",
            MinPrice = 100m,
            MaxPrice = 350m,
            SortBy = "name_asc"
        });
        Assert.Equal(new[] { "Alpha Buds", "Beta Cans" }, filteredBrandPrice.Items.Select(x => x.Name).ToArray());

        // Stock health filter keeps accurate facet counts from full filtered set
        var lowOnly = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams { StockHealth = "low", SortBy = "stock_asc" });
        Assert.Single(lowOnly.Items);
        Assert.Equal("Beta Cans", lowOnly.Items[0].Name);
        Assert.Equal(1, lowOnly.LowStockCount);
        Assert.Equal(1, lowOnly.OutOfStockCount);

        var outOnly = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams { StockHealth = "out", InStock = false });
        Assert.Single(outOnly.Items);
        Assert.Equal("Gamma Speaker", outOnly.Items[0].Name);

        // Inactive status + rating_desc + stock_desc + name_desc
        var inactive = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams { Status = "inactive" });
        Assert.Single(inactive.Items);
        Assert.Equal("Delta Archived", inactive.Items[0].Name);

        var byRating = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams { SortBy = "rating_desc" });
        Assert.Equal("Alpha Buds", byRating.Items[0].Name);

        var byStockDesc = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams { SortBy = "stock_desc" });
        Assert.Equal("Alpha Buds", byStockDesc.Items[0].Name);

        var byNameDesc = await service.GetProductCardsPagedAsync(new ProductCatalogQueryParams { SortBy = "name_desc" });
        Assert.Equal("Gamma Speaker", byNameDesc.Items[0].Name);
    }

    [Fact]
    public async Task InventorySummaryAndPaginatedInputs_ReturnExpectedAggregatesAndFiltering()
    {
        var supplierOwner = new User { Id = "u-sup-1", FirstName = "Sup", LastName = "Owner", Username = "sup1", Email = "sup1@test.local", PhoneNumber = "09128881111", PasswordHash = "h", RefreshToken = "", ProfilePictureUrl = "" };
        var category = new Category { Name = "Cat", Description = "D" };
        var brand = new Brand { Name = "Brand", Description = "D" };
        var supplier = new Supplier { Name = "Acme Supply", Email = "s@test.local", Info = "", Phone = "021", Address = "Tehran", UserId = supplierOwner.Id };
        var space = new StorageSpace { Name = "Main WH", Code = "WH1", Address = "A", Description = "D", Capacity = 100 };
        _dbContext.Users.Add(supplierOwner);
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Suppliers.Add(supplier);
        _dbContext.StorageSpaces.Add(space);
        await _dbContext.SaveChangesAsync();

        var expiringProduct = new Product { Name = "Expiring Milk", Description = "D", CategoryId = category.Id, BrandId = brand.Id, IsActive = true, HasExpirationDate = true, StorageLocationNote = "" };
        var outProduct = new Product { Name = "Out Item", Description = "D", CategoryId = category.Id, BrandId = brand.Id, IsActive = true, HasExpirationDate = false, StorageLocationNote = "" };
        _dbContext.Products.AddRange(expiringProduct, outProduct);
        await _dbContext.SaveChangesAsync();

        var batch1 = new ProductInventoryBatch { ProductId = expiringProduct.Id, BatchNumber = "LOT-EX-1", Quantity = 5, CostPrice = 10m, SellingPrice = 15m, Currency = "IRR", PricingTier = "retail", EffectiveDate = DateTime.UtcNow.AddDays(-2), ExpiryDate = DateTime.UtcNow.AddDays(10), SupplierId = supplier.Id, Notes = "Fresh batch" };
        var batch2 = new ProductInventoryBatch { ProductId = outProduct.Id, BatchNumber = "LOT-ZERO-2", Quantity = 10, SoldQuantity = 10, CostPrice = 10m, SellingPrice = 20m, Currency = "IRR", PricingTier = "retail", EffectiveDate = DateTime.UtcNow.AddDays(-1), SupplierId = supplier.Id, Notes = "Sold out" };
        _dbContext.InventoryBatch.AddRange(batch1, batch2);
        await _dbContext.SaveChangesAsync();

        _dbContext.ProductStocks.AddRange(
            new ProductStock { ProductId = expiringProduct.Id, ProductInventoryBatchId = batch1.Id, SpaceId = space.Id, Quantity = 5, ReservedQuantity = 1, ReorderThreshold = 10, LocationNote = "" },
            new ProductStock { ProductId = outProduct.Id, ProductInventoryBatchId = batch2.Id, SpaceId = space.Id, Quantity = 0, ReservedQuantity = 0, ReorderThreshold = 5, LocationNote = "" });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var service = new InventoryService(_unitOfWork);
        var summary = await service.GetSummaryAsync();

        Assert.Equal(2, summary.TotalSkus);
        Assert.Equal(5, summary.TotalStockUnits);
        Assert.Equal(1, summary.LowStockCount);
        Assert.Equal(1, summary.OutOfStockCount);
        Assert.Equal(1, summary.ExpiringSoonCount);
        Assert.Equal(1, summary.SpacesCount);

        var pagedInputs = await service.GetInputsPagedAsync(new InventoryInputsQueryParams
        {
            SupplierId = supplier.Id,
            Search = "LOT-EX",
            Page = 1,
            PageSize = 200
        });
        Assert.Equal(100, pagedInputs.PageSize);
        Assert.Equal(1, pagedInputs.TotalCount);
        Assert.Equal("LOT-EX-1", pagedInputs.Items[0].BatchNumber);
        Assert.Equal("Acme Supply", pagedInputs.Items[0].SupplierName);
    }

    [Fact]
    public async Task OrderAnalytics_CustomerSegments_AndConsolidatedAnalyticsOverview_ComputeServerSide()
    {
        var category = new Category { Name = "Audio", Description = "D" };
        var brand = new Brand { Name = "JBL", Description = "D" };
        var vip = new User { Id = "u-vip", FirstName = "Sara", LastName = "VIP", Username = "sara", Email = "sara@test.local", PhoneNumber = "09123334444", PasswordHash = "h", RefreshToken = "", ProfilePictureUrl = "" };
        var inactive = new User { Id = "u-idle", FirstName = "Idle", LastName = "User", Username = "idle", Email = "idle@test.local", PhoneNumber = "09125556666", PasswordHash = "h", RefreshToken = "", ProfilePictureUrl = "" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Users.AddRange(vip, inactive);
        await _dbContext.SaveChangesAsync();

        var product = CreateRichProduct("Flip 6", category.Id, brand.Id, 200m, qty: 15, active: true, rating: 5, reviewerUserId: vip.Id);
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();

        var now = DateTime.UtcNow;
        for (var i = 1; i <= 6; i++)
        {
            var order = MakeOrder($"ORD-VIP-{i}", vip.Id, OrderStatus.Completed, OrderChannel.Online, OrderSource.Storefront, now.AddHours(-i), product.Id, 1, 200m);
            order.Payments.Add(new Payment { Id = $"PAY-VIP-{i}", Amount = 200m, Method = PaymentMethod.OnlineGateway, Status = PaymentStatus.Completed, PaymentDate = now.AddHours(-i), RowVersion = Array.Empty<byte>(), TransactionId = "" });
            _dbContext.Orders.Add(order);
        }
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var orderService = CreateOrderService();
        var analytics = await orderService.GetOrderAnalyticsAsync(new OrderAnalyticsQueryParams { Range = "weekly" });
        Assert.Equal(6, analytics.TotalOrders);
        Assert.Equal(1200m, analytics.TotalRevenue);
        Assert.Equal(200m, analytics.AverageOrderValue);
        Assert.Equal(1, analytics.UniqueCustomers);

        var segments = await orderService.GetCustomerSegmentsAsync(new CustomerSegmentsQueryParams { Page = 1, PageSize = 20 });
        Assert.Equal(2, segments.TotalCustomers);
        Assert.Equal(1, segments.ActiveCustomers);
        Assert.Equal(1200m, segments.TotalRevenue);
        Assert.Equal("vip", segments.Items[0].Segment);
        Assert.Equal("inactive", segments.Items[1].Segment);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var analyticsService = new AnalyticsService(_unitOfWork, memoryCache);
        var overview = await analyticsService.GetOverviewAsync(new AnalyticsQueryDto { Range = "weekly", CategoryId = category.Id, BrandId = brand.Id });
        Assert.Equal(1200m, overview.Kpis.Revenue);
        Assert.Equal(6, overview.Kpis.Orders);
        Assert.Single(overview.TopProducts);

        // Second call returns cached snapshot
        var cachedOverview = await analyticsService.GetOverviewAsync(new AnalyticsQueryDto { Range = "weekly", CategoryId = category.Id, BrandId = brand.Id });
        Assert.Equal(overview.UpdatedAt, cachedOverview.UpdatedAt);
    }

    [Fact]
    public async Task PromotionDiscounts_IncludeResolvedScopeLabels_AndUserPickerSupportsSearchRoleAndPaging()
    {
        var category = new Category { Name = "Skincare", Description = "D" };
        var brand = new Brand { Name = "Nivea", Description = "D" };
        var customerRole = new Role { Name = "Customer" };
        var adminRole = new Role { Name = "Admin" };
        var user = new User { Id = "u-pick-1", FirstName = "Nadia", LastName = "Karimi", Username = "nadia", Email = "nadia@test.local", PhoneNumber = "09127778888", PasswordHash = "h", RefreshToken = "", ProfilePictureUrl = "" };
        var staff = new User { Id = "u-staff-1", FirstName = "Reza", LastName = "Admin", Username = "reza", Email = "reza@test.local", PhoneNumber = "09129990000", PasswordHash = "h", RefreshToken = "", ProfilePictureUrl = "" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Roles.AddRange(customerRole, adminRole);
        _dbContext.Users.AddRange(user, staff);
        await _dbContext.SaveChangesAsync();

        var product = CreateRichProduct("Hydra Cream", category.Id, brand.Id, 120m, qty: 10, active: true, rating: 4, reviewerUserId: user.Id);
        _dbContext.Products.Add(product);
        _dbContext.UserRoles.AddRange(
            new UserRole { UserId = user.Id, RoleId = customerRole.Id },
            new UserRole { UserId = staff.Id, RoleId = adminRole.Id });
        await _dbContext.SaveChangesAsync();

        var promoService = new PromotionService(_unitOfWork, _mapper, new Mock<IRedisCacheService>().Object);
        var created = await promoService.CreateDiscountAsync(new CreateDiscountRequestDto
        {
            Code = "SCOPE20",
            DiscountType = "percentage",
            Amount = 20m,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(10),
            Scope = new DiscountScopeDto
            {
                Type = "products",
                ProductIds = new List<long> { product.Id },
                CategoryIds = new List<int> { category.Id },
                BrandIds = new List<int> { brand.Id },
                UserIds = new List<string> { user.Id },
                RoleIds = new List<int> { customerRole.Id }
            }
        });

        var discounts = (await promoService.GetAllDiscountsAsync()).ToList();
        Assert.Single(discounts);
        var labels = discounts[0].ScopeLabels;
        Assert.Equal("Hydra Cream", Assert.Single(labels.Products).Label);
        Assert.Equal("Skincare", Assert.Single(labels.Categories).Label);
        Assert.Equal("Nivea", Assert.Single(labels.Brands).Label);
        Assert.Contains("Nadia Karimi", Assert.Single(labels.Users).Label);
        Assert.Equal("Customer", Assert.Single(labels.Roles).Label);

        // User picker search + role filter + pageSize cap
        var userService = new UserService(
            _unitOfWork,
            _mapper,
            new Mock<IPasswordHasher>().Object,
            new Mock<ICurrentUserService>().Object,
            new Mock<IJwtTokenGenerator>().Object,
            Options.Create(new JwtSettings { Key = "test-key-must-be-at-least-32-chars-long!!", Issuer = "i", Audience = "a" }));

        var picked = await userService.GetUsersPagedAsync(new UserQueryParams
        {
            Search = "nadia",
            Role = "Customer",
            Page = 1,
            PageSize = 500
        });
        Assert.Equal(100, picked.PageSize);
        var row = Assert.Single(picked.Items);
        Assert.Equal("u-pick-1", row.Id);
        Assert.Equal("Nadia Karimi", row.FullName);
        Assert.Contains("Customer", row.Roles);
    }

    [Fact]
    public async Task CreateManualOrder_ReplaysIdempotencyKeyPerUser_AndAllowsRetryAfterFailure()
    {
        var calls = 0;
        var orderServiceMock = new Mock<IOrderService>();
        orderServiceMock
            .Setup(s => s.CreateManualOrderAsync(It.IsAny<CreateManualOrderRequest>()))
            .ReturnsAsync(() =>
            {
                var attempt = Interlocked.Increment(ref calls);
                if (attempt == 1) throw new InvalidOperationException("Transient DB error");
                return new OrderDto { Id = $"ORD-{attempt}" };
            });

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.SetupGet(u => u.UserId).Returns("admin-1");
        var homeCacheMock = new Mock<IHomeCacheService>();
        var controller = new OrderController(orderServiceMock.Object, homeCacheMock.Object, currentUserMock.Object, new Mock<IUserService>().Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };
        controller.Request.Headers["Idempotency-Key"] = "idem-order-1";

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());

        // First call fails -> NOT cached
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.CreateManualOrder(new CreateManualOrderRequest(), memoryCache));

        // Second call succeeds -> cached per user
        var firstOk = Assert.IsType<CreatedAtActionResult>((await controller.CreateManualOrder(new CreateManualOrderRequest(), memoryCache)).Result);
        var firstOrder = Assert.IsType<OrderDto>(firstOk.Value);
        Assert.Equal("ORD-2", firstOrder.Id);

        // Duplicate replay by SAME user returns original order without re-calling service
        var replayOk = Assert.IsType<CreatedAtActionResult>((await controller.CreateManualOrder(new CreateManualOrderRequest(), memoryCache)).Result);
        var replayOrder = Assert.IsType<OrderDto>(replayOk.Value);
        Assert.Equal("ORD-2", replayOrder.Id);
        Assert.Equal(2, calls);

        // Same key from DIFFERENT user is isolated and executes a new order
        currentUserMock.SetupGet(u => u.UserId).Returns("admin-2");
        var otherUserOk = Assert.IsType<CreatedAtActionResult>((await controller.CreateManualOrder(new CreateManualOrderRequest(), memoryCache)).Result);
        var otherUserOrder = Assert.IsType<OrderDto>(otherUserOk.Value);
        Assert.Equal("ORD-3", otherUserOrder.Id);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task UpdateProductAsync_PersistsHasExpirationDate_AndClearsExpiryDateWhenNullOrDisabled()
    {
        var supplierOwner = new User { Id = "u-sup-2", FirstName = "Sup", LastName = "Owner", Username = "sup2", Email = "sup2@test.local", PhoneNumber = "09128882222", PasswordHash = "h", RefreshToken = "", ProfilePictureUrl = "" };
        var category = new Category { Name = "Food", Description = "D" };
        var brand = new Brand { Name = "Fresh", Description = "D" };
        var supplier = new Supplier { Name = "Sup", Email = "s@t.local", Info = "", Phone = "1", Address = "A", UserId = supplierOwner.Id };
        _dbContext.Users.Add(supplierOwner);
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Suppliers.Add(supplier);
        await _dbContext.SaveChangesAsync();

        var service = new ProductService(_unitOfWork, _mapper, _imageHelperMock.Object);
        var initialExpiry = new DateTime(2027, 8, 15, 0, 0, 0, DateTimeKind.Utc);

        var created = await service.AddProductAsync(new CreateProductRequest
        {
            Name = "Yogurt",
            Description = "Fresh yogurt",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            HasExpirationDate = true,
            Prices = new List<PriceDto>
            {
                new() { Amount = 25m, CostPrice = 15m, Currency = "IRR", Quantity = 10, EffectiveDate = DateTime.UtcNow, ExpiryDate = initialExpiry }
            }
        });
        _dbContext.ChangeTracker.Clear();

        Assert.True(created.HasExpirationDate);
        Assert.Equal(initialExpiry, Assert.Single(created.Prices).ExpiryDate);

        // Verify JSON null and empty string both deserialize to null ExpiryDate
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        jsonOptions.Converters.Add(new NullableDateTimeJsonConverter());
        var parsedNullPrice = JsonSerializer.Deserialize<PriceDto>("{\"amount\":25,\"expiryDate\":null}", jsonOptions)!;
        var parsedEmptyPrice = JsonSerializer.Deserialize<PriceDto>("{\"amount\":25,\"expiryDate\":\"\"}", jsonOptions)!;
        Assert.Null(parsedNullPrice.ExpiryDate);
        Assert.Null(parsedEmptyPrice.ExpiryDate);

        // Clear expiryDate while keeping hasExpirationDate=true
        var clearedWhileEnabled = await service.UpdateProductAsync(created.Id, new UpdateProductRequest
        {
            Name = "Yogurt",
            Description = "Fresh yogurt",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            HasExpirationDate = true,
            Prices = new List<PriceDto>
            {
                new() { Amount = 25m, CostPrice = 15m, Currency = "IRR", Quantity = 10, EffectiveDate = DateTime.UtcNow, ExpiryDate = null }
            }
        });
        _dbContext.ChangeTracker.Clear();

        Assert.True(clearedWhileEnabled.HasExpirationDate);
        Assert.Null(Assert.Single(clearedWhileEnabled.Prices).ExpiryDate);

        // Set an expiryDate again, then flip hasExpirationDate=false with Prices=null -> must clear existing batch dates
        await service.UpdateProductAsync(created.Id, new UpdateProductRequest
        {
            Name = "Yogurt",
            Description = "Fresh yogurt",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            HasExpirationDate = true,
            Prices = new List<PriceDto>
            {
                new() { Amount = 25m, CostPrice = 15m, Currency = "IRR", Quantity = 10, EffectiveDate = DateTime.UtcNow, ExpiryDate = initialExpiry }
            }
        });
        _dbContext.ChangeTracker.Clear();

        var disabled = await service.UpdateProductAsync(created.Id, new UpdateProductRequest
        {
            Name = "Yogurt",
            Description = "Fresh yogurt",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            HasExpirationDate = false,
            Prices = null
        });
        _dbContext.ChangeTracker.Clear();

        Assert.False(disabled.HasExpirationDate);
        Assert.All(disabled.Prices, p => Assert.Null(p.ExpiryDate));

        var dbProduct = await _dbContext.Products.AsNoTracking().Include(p => p.Batches).FirstAsync(p => p.Id == created.Id);
        Assert.False(dbProduct.HasExpirationDate);
        Assert.All(dbProduct.Batches.Where(b => !b.IsDeleted), b => Assert.Null(b.ExpiryDate));
    }

    [Fact]
    public void OrderStatusChannelCreatedTimeIndex_ExistsAndMigrationSnapshotIsClean()
    {
        var model = _dbContext.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;
        var orderEntity = model.FindEntityType(typeof(Order))!;
        var idx = orderEntity.GetIndexes().FirstOrDefault(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "Status", "Channel", "CreatedTime" }));
        Assert.NotNull(idx);
        Assert.Equal(new[] { false, false, true }, idx!.IsDescending);

        var sqlOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost;Database=SnapshotCheck;Trusted_Connection=True;")
            .Options;
        using var sqlContext = new AppDbContext(sqlOptions);
        Assert.False(sqlContext.Database.HasPendingModelChanges());
    }

    private OrderService CreateOrderService() => new(
        _unitOfWork,
        new Mock<IBasketService>().Object,
        _mapper,
        new Mock<IRedisCacheService>().Object,
        new Mock<IFinanceService>().Object);

    private static Order MakeOrder(
        string id,
        string customerId,
        OrderStatus status,
        OrderChannel channel,
        OrderSource source,
        DateTime createdTime,
        long productId,
        decimal quantity,
        decimal unitPrice) => new()
    {
        Id = id,
        CustomerId = customerId,
        Status = status,
        Channel = channel,
        Source = source,
        CreatedTime = createdTime,
        RowVersion = Array.Empty<byte>(),
        Items = new List<OrderItem>
        {
            new() { ProductId = productId, Quantity = quantity, UnitPrice = unitPrice }
        }
    };

    private static Product CreateRichProduct(string name, int categoryId, int brandId, decimal price, int qty, bool active, int rating, string reviewerUserId) => new()
    {
        Name = name,
        Description = new string('D', 500),
        CategoryId = categoryId,
        BrandId = brandId,
        IsActive = active,
        Status = active ? ProductStatus.Active : ProductStatus.Inactive,
        Availability = qty > 0 ? ProductAvailability.Available : ProductAvailability.OutOfStock,
        StorageLocationNote = "",
        ContentBlocks = new List<ProductContentBlock>
        {
            new() { ClientId = "b1", Type = "paragraph", Text = "Long intro payload", SortOrder = 0 }
        },
        Images = new List<ProductImage>
        {
            new() { ImageUrl = $"images/products/{name.ToLowerInvariant().Replace(' ', '-')}.webp", IsPrimary = true }
        },
        Batches = new List<ProductInventoryBatch>
        {
            new()
            {
                BatchNumber = $"B-{name}",
                CostPrice = price * 0.6m,
                SellingPrice = price,
                Currency = "IRR",
                PricingTier = "retail",
                EffectiveDate = DateTime.UtcNow.AddDays(-1),
                Quantity = qty,
                SoldQuantity = 0,
                Notes = ""
            }
        },
        Stocks = qty > 0
            ? new List<ProductStock> { new() { Quantity = qty, ReservedQuantity = 0, ReorderThreshold = 5, LocationNote = "" } }
            : new List<ProductStock>(),
        Reviews = new List<ProductReview>
        {
            new() { UserId = reviewerUserId, ReviewerName = "Reviewer", Rating = rating, Comment = "ok", IsApproved = true, Status = ProductReviewStatus.Approved }
        }
    };

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
