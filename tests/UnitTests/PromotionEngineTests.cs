using System.Text.Json;
using Application.Configuration;
using Application.DTOs;
using Application.Interfaces;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
using MapsterMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;

namespace UnitTests;

public class PromotionEngineTests
{
    private static (AppDbContext Db, UnitOfWork Uow, PromotionService Promotions, FinanceService Finance, OrderService Orders) CreateFixture()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new AppDbContext(options);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
        var cache = new Mock<IRedisCacheService>();
        var basket = new Mock<IBasketService>();
        var mapper = new Mock<IMapper>();
        mapper.Setup(m => m.Map<ShippingAddress>(It.IsAny<ShippingAddressDto>()))
            .Returns((ShippingAddressDto dto) => new ShippingAddress
            {
                AddressLine1 = dto?.AddressLine1 ?? "",
                Street = dto?.Street ?? "",
                City = dto?.City ?? "",
                State = dto?.State ?? "",
                PostalCode = dto?.PostalCode ?? "",
                Country = dto?.Country ?? ""
            });
        mapper.Setup(m => m.Map<OrderDto>(It.IsAny<Order>()))
            .Returns((Order o) => new OrderDto
            {
                Id = o.Id,
                CustomerId = o.CustomerId,
                Status = o.Status.ToString(),
                DiscountAmount = o.DiscountAmount,
                AppliedPromotionCode = o.AppliedPromotionCode,
                AppliedPromotionId = o.AppliedPromotionId,
                TaxRate = o.TaxRate,
                TaxAmount = o.TaxAmount,
                ShippingAmount = o.ShippingAmount,
                TotalAmount = o.TotalAmount,
                FinalTotal = o.FinalAmount
            });

        var promotions = new PromotionService(uow, mapper.Object, cache.Object);
        var finance = new FinanceService(uow);
        var orders = new OrderService(uow, basket.Object, mapper.Object, cache.Object, finance, paymentService: null, gatewayOptions: null, promotionService: promotions);
        return (db, uow, promotions, finance, orders);
    }

    private static async Task<(Category RootCat, Category LeafCat, Brand BrandA, Brand BrandB, Product ProdA, Product ProdB, User User1, User User2, Role VipRole)> SeedCatalogAndUsersAsync(AppDbContext db)
    {
        var rootCat = new Category { Name = "Electronics", Description = "Root" };
        db.Categories.Add(rootCat);
        await db.SaveChangesAsync();

        var midCat = new Category { Name = "Phones", Description = "Mid", ParentId = rootCat.Id };
        db.Categories.Add(midCat);
        await db.SaveChangesAsync();

        var leafCat = new Category { Name = "Smartphones", Description = "Leaf", ParentId = midCat.Id };
        var foodCat = new Category { Name = "Food", Description = "Food" };
        db.Categories.AddRange(leafCat, foodCat);

        var brandA = new Brand { Name = "BrandA", Description = "A" };
        var brandB = new Brand { Name = "BrandB", Description = "B" };
        db.Brands.AddRange(brandA, brandB);

        var user1 = new User { Id = "u-1", FirstName = "Ali", LastName = "A", Email = "u1@example.com", PhoneNumber = "09120000001", Username = "u1", PasswordHash = "", IsActive = true };
        var user2 = new User { Id = "u-2", FirstName = "Sara", LastName = "S", Email = "u2@example.com", PhoneNumber = "09120000002", Username = "u2", PasswordHash = "", IsActive = true };
        var vipRole = new Role { Name = "VIP" };
        db.Users.AddRange(user1, user2);
        db.Roles.Add(vipRole);
        await db.SaveChangesAsync();

        db.UserRoles.Add(new UserRole { UserId = user1.Id, RoleId = vipRole.Id });

        var prodA = new Product { Name = "Phone X", Description = "Phone", StorageLocationNote = "", CategoryId = leafCat.Id, BrandId = brandA.Id, IsActive = true };
        var prodB = new Product { Name = "Bread", Description = "Bread", StorageLocationNote = "", CategoryId = foodCat.Id, BrandId = brandB.Id, IsActive = true };
        db.Products.AddRange(prodA, prodB);
        await db.SaveChangesAsync();

        var batchA = new ProductInventoryBatch { ProductId = prodA.Id, BatchNumber = "BA", Quantity = 20, CostPrice = 50_000m, SellingPrice = 100_000m, Currency = "IRR", PricingTier = "retail", Notes = "", EffectiveDate = DateTime.UtcNow.AddDays(-2) };
        var batchB = new ProductInventoryBatch { ProductId = prodB.Id, BatchNumber = "BB", Quantity = 20, CostPrice = 100_000m, SellingPrice = 200_000m, Currency = "IRR", PricingTier = "retail", Notes = "", EffectiveDate = DateTime.UtcNow.AddDays(-2) };
        db.InventoryBatch.AddRange(batchA, batchB);
        await db.SaveChangesAsync();

        db.ProductStocks.AddRange(
            new ProductStock { ProductId = prodA.Id, ProductInventoryBatchId = batchA.Id, Quantity = 20, RowVersion = new byte[] { 1 }, CreatedTime = DateTime.UtcNow },
            new ProductStock { ProductId = prodB.Id, ProductInventoryBatchId = batchB.Id, Quantity = 20, RowVersion = new byte[] { 2 }, CreatedTime = DateTime.UtcNow }
        );
        await db.SaveChangesAsync();

        return (rootCat, leafCat, brandA, brandB, prodA, prodB, user1, user2, vipRole);
    }

    [Fact]
    public async Task CreateAndGetDiscounts_PersistsAndReturnsFullScopeObjectAndSupportsJsonConverter()
    {
        var (db, _, promotions, _, _) = CreateFixture();
        using var _ = db;
        var (rootCat, _, brandA, _, prodA, _, user1, _, vipRole) = await SeedCatalogAndUsersAsync(db);

        var created = await promotions.CreateDiscountAsync(new CreateDiscountRequestDto
        {
            Code = "fullscope",
            DiscountType = "percentage",
            Amount = 20m,
            MaxDiscountAmount = 50_000m,
            PerUserMaxUsage = 2,
            MaxUsage = 10,
            IsStackable = true,
            Priority = 5,
            Channel = "online",
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(5),
            Scope = new DiscountScopeDto
            {
                Type = "brands",
                ProductIds = new List<long> { prodA.Id },
                CategoryIds = new List<int> { rootCat.Id },
                BrandIds = new List<int> { brandA.Id },
                UserIds = new List<string> { user1.Id },
                RoleIds = new List<int> { vipRole.Id },
                BranchIds = new List<string> { "online-store-branch" }
            }
        });

        Assert.Equal("FULLSCOPE", created.Code);
        Assert.Equal("brands", created.Scope.Type);
        Assert.Equal("online", created.Channel);
        Assert.Equal(50_000m, created.MaxDiscountAmount);
        Assert.Equal(2, created.PerUserMaxUsage);
        Assert.True(created.IsStackable);
        Assert.Equal(5, created.Priority);

        var fetched = await promotions.GetDiscountAsync(created.Id);
        Assert.Contains(prodA.Id, fetched.Scope.ProductIds);
        Assert.Contains(rootCat.Id, fetched.Scope.CategoryIds);
        Assert.Contains(brandA.Id, fetched.Scope.BrandIds);
        Assert.Contains(user1.Id, fetched.Scope.UserIds);
        Assert.Contains(vipRole.Id, fetched.Scope.RoleIds);
        Assert.Contains("online-store-branch", fetched.Scope.BranchIds);

        var all = (await promotions.GetAllDiscountsAsync()).ToList();
        Assert.Single(all);
        Assert.Contains(brandA.Id, all[0].Scope.BrandIds);

        // Verify JsonConverter supports legacy string input AND always writes object output
        var fromLegacyString = JsonSerializer.Deserialize<DiscountScopeDto>("\"categories\"");
        Assert.Equal("categories", fromLegacyString!.Type);
        var fromObject = JsonSerializer.Deserialize<DiscountScopeDto>("""{"type":"brands","brandIds":[1,2],"branchIds":["b1"]}""");
        Assert.Equal("brands", fromObject!.Type);
        Assert.Equal(new[] { 1, 2 }, fromObject.BrandIds);
        var serialized = JsonSerializer.Serialize(fetched.Scope, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"type\":\"brands\"", serialized);
        Assert.Contains("\"brandIds\":[", serialized);
    }

    [Fact]
    public async Task CalculateDiscount_IgnoresClientPriceCategoryAndBrand_AndPreventsFallthrough()
    {
        var (db, _, promotions, _, _) = CreateFixture();
        using var _ = db;
        var (rootCat, _, brandA, _, _, prodB, _, _, _) = await SeedCatalogAndUsersAsync(db);

        await promotions.CreateDiscountAsync(new CreateDiscountRequestDto
        {
            Code = "BRANDA20",
            DiscountType = "percentage",
            Amount = 20m,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(5),
            Scope = new DiscountScopeDto { Type = "brands", BrandIds = new List<int> { brandA.Id } }
        });

        // Empty product target list must NOT fall through to discounting all items
        await promotions.CreateDiscountAsync(new CreateDiscountRequestDto
        {
            Code = "EMPTYPROD",
            DiscountType = "percentage",
            Amount = 30m,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(5),
            Scope = new DiscountScopeDto { Type = "products", ProductIds = new List<long>() }
        });

        // Client spoofs BrandId, CategoryId, and UnitPrice for prodB (actual: BrandB, Food, 200k)
        var spoofedResult = await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "BRANDA20",
            Items = new List<DiscountCalculationItemDto>
            {
                new() { ProductId = prodB.Id, Quantity = 1, UnitPrice = 9_999_999m, CategoryId = rootCat.Id, BrandId = brandA.Id }
            }
        });

        Assert.False(spoofedResult.IsApplicable);
        Assert.Equal(200_000m, spoofedResult.Subtotal); // server DB price used, NOT 9,999,999
        Assert.Equal(0m, spoofedResult.DiscountAmount);
        Assert.False(string.IsNullOrWhiteSpace(spoofedResult.Message));

        var emptyTargetResult = await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "EMPTYPROD",
            Items = new List<DiscountCalculationItemDto> { new() { ProductId = prodB.Id, Quantity = 1 } }
        });
        Assert.False(emptyTargetResult.IsApplicable);
        Assert.Equal(0m, emptyTargetResult.DiscountAmount);
    }

    [Fact]
    public async Task CalculateDiscount_CategoryScope_IncludesDescendantSubcategories()
    {
        var (db, _, promotions, _, _) = CreateFixture();
        using var _ = db;
        var (rootCat, _, _, _, prodA, prodB, _, _, _) = await SeedCatalogAndUsersAsync(db);

        await promotions.CreateDiscountAsync(new CreateDiscountRequestDto
        {
            Code = "ELEC10",
            DiscountType = "percentage",
            Amount = 10m,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(5),
            Scope = new DiscountScopeDto { Type = "categories", CategoryIds = new List<int> { rootCat.Id } }
        });

        // prodA is in grandchild category Smartphones -> matched when IncludeSubcategories = true
        var matched = await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "ELEC10",
            IncludeSubcategories = true,
            Items = new List<DiscountCalculationItemDto>
            {
                new() { ProductId = prodA.Id, Quantity = 2 }, // 200k eligible
                new() { ProductId = prodB.Id, Quantity = 1 }  // 200k ineligible
            }
        });
        Assert.True(matched.IsApplicable);
        Assert.Equal(400_000m, matched.Subtotal);
        Assert.Equal(200_000m, matched.EligibleSubtotal);
        Assert.Equal(20_000m, matched.DiscountAmount);
        Assert.Single(matched.Lines);
        Assert.Equal(prodA.Id, matched.Lines[0].ProductId);

        // When IncludeSubcategories = false, grandchild does not match
        var excluded = await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "ELEC10",
            IncludeSubcategories = false,
            Items = new List<DiscountCalculationItemDto> { new() { ProductId = prodA.Id, Quantity = 1 } }
        });
        Assert.False(excluded.IsApplicable);
    }

    [Fact]
    public async Task CalculateDiscount_EnforcesChannelBranchUserRoleAndPerUserLimit()
    {
        var (db, _, promotions, finance, _) = CreateFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();
        var (_, _, _, _, prodA, _, user1, user2, vipRole) = await SeedCatalogAndUsersAsync(db);

        var created = await promotions.CreateDiscountAsync(new CreateDiscountRequestDto
        {
            Code = "VIPPOS",
            DiscountType = "fixed",
            Amount = 25_000m,
            Channel = "physical_pos",
            PerUserMaxUsage = 1,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(5),
            Scope = new DiscountScopeDto
            {
                Type = "roles",
                RoleIds = new List<int> { vipRole.Id },
                BranchIds = new List<string> { "default-branch" }
            }
        });

        // Wrong channel
        Assert.False((await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "VIPPOS", UserId = user1.Id, Channel = "online", BranchId = "default-branch",
            Items = new List<DiscountCalculationItemDto> { new() { ProductId = prodA.Id, Quantity = 1 } }
        })).IsApplicable);

        // Wrong branch
        Assert.False((await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "VIPPOS", UserId = user1.Id, Channel = "physical_pos", BranchId = "online-store-branch",
            Items = new List<DiscountCalculationItemDto> { new() { ProductId = prodA.Id, Quantity = 1 } }
        })).IsApplicable);

        // User without VIP role
        Assert.False((await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "VIPPOS", UserId = user2.Id, Channel = "physical_pos", BranchId = "default-branch",
            Items = new List<DiscountCalculationItemDto> { new() { ProductId = prodA.Id, Quantity = 1 } }
        })).IsApplicable);

        // Eligible VIP user
        Assert.True((await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "VIPPOS", UserId = user1.Id, Channel = "physical_pos", BranchId = "default-branch",
            Items = new List<DiscountCalculationItemDto> { new() { ProductId = prodA.Id, Quantity = 1 } }
        })).IsApplicable);

        // Record a redemption -> PerUserMaxUsage = 1 blocks second use
        var discount = await db.Discount.SingleAsync(d => d.PromotionId == created.Id);
        var order = new Order
        {
            Id = "ord-red-1", CustomerId = user1.Id, RowVersion = new byte[] { 1 },
            ShippingAddress = new ShippingAddress { AddressLine1 = "1", Street = "1", City = "Tehran", State = "Tehran", PostalCode = "1", Country = "Iran" }
        };
        db.Orders.Add(order);
        db.PromotionRedemptions.Add(new PromotionRedemption
        {
            Id = Guid.NewGuid().ToString(),
            PromotionId = created.Id,
            DiscountId = discount.Id,
            OrderId = order.Id,
            UserId = user1.Id,
            DiscountAmount = 25_000m,
            RedeemedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var secondAttempt = await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "VIPPOS", UserId = user1.Id, Channel = "physical_pos", BranchId = "default-branch",
            Items = new List<DiscountCalculationItemDto> { new() { ProductId = prodA.Id, Quantity = 1 } }
        });
        Assert.False(secondAttempt.IsApplicable);
    }

    [Fact]
    public async Task CalculateDiscount_CapsPercentageAndBalancesRoundingRemainderOnLastLine()
    {
        var (db, _, promotions, _, _) = CreateFixture();
        using var _ = db;
        var (_, _, _, _, prodA, _, _, _, _) = await SeedCatalogAndUsersAsync(db);

        await promotions.CreateDiscountAsync(new CreateDiscountRequestDto
        {
            Code = "CAP50",
            DiscountType = "percentage",
            Amount = 50m,
            MaxDiscountAmount = 100_000m,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(5),
            Scope = new DiscountScopeDto { Type = "all" }
        });

        var result = await promotions.CalculateDiscountAsync(new DiscountCalculationRequestDto
        {
            Code = "CAP50",
            Items = new List<DiscountCalculationItemDto>
            {
                new() { ProductId = prodA.Id, Quantity = 1 }, // 100k
                new() { ProductId = prodA.Id, Quantity = 1 }, // 100k
                new() { ProductId = prodA.Id, Quantity = 1 }  // 100k
            }
        });

        Assert.True(result.IsApplicable);
        Assert.Equal(300_000m, result.Subtotal);
        Assert.Equal(100_000m, result.DiscountAmount); // capped from 150k down to 100k
        Assert.Equal(3, result.Lines.Count);
        Assert.Equal(100_000m, result.Lines.Sum(l => l.DiscountAmount));
        Assert.Equal(33_333m, result.Lines[0].DiscountAmount);
        Assert.Equal(33_333m, result.Lines[1].DiscountAmount);
        Assert.Equal(33_334m, result.Lines[2].DiscountAmount);
    }

    [Fact]
    public async Task OrderService_EnforcesDiscountCode_PopulatesOrderItems_AndReleasesOnCancelAndFullReturn()
    {
        var (db, _, promotions, finance, orders) = CreateFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();
        var (_, _, _, _, prodA, prodB, user1, _, _) = await SeedCatalogAndUsersAsync(db);

        var promo = await promotions.CreateDiscountAsync(new CreateDiscountRequestDto
        {
            Code = "ORDER50K",
            DiscountType = "fixed",
            Amount = 50_000m,
            MaxUsage = 5,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(5),
            Scope = new DiscountScopeDto { Type = "order" }
        });

        // 1) Storefront order with DiscountCode, TaxRate, ShippingAmount
        var storefrontOrder = await orders.CreateStorefrontOrderAsync(new CreateStorefrontOrderRequest
        {
            UserId = user1.Id,
            PaymentMethod = "cash",
            DiscountCode = "ORDER50K",
            TaxRate = 0.10m,
            ShippingAmount = 20_000m,
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = prodA.Id, Quantity = 1, Price = 100_000m }, // 100k / 300k
                new() { ProductId = prodB.Id, Quantity = 1, Price = 200_000m }  // 200k / 300k
            }
        });

        var persisted = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == storefrontOrder.Id);
        Assert.Equal("ORDER50K", persisted.AppliedPromotionCode);
        Assert.Equal(promo.Id, persisted.AppliedPromotionId);
        Assert.Equal(50_000m, persisted.DiscountAmount);
        // NetSubtotal = 300k - 50k = 250k; Tax (10%) = 25k; Shipping = 20k; FinalAmount = 295k
        Assert.Equal(250_000m, persisted.NetSubtotal);
        Assert.Equal(25_000m, persisted.TaxAmount);
        Assert.Equal(295_000m, persisted.FinalAmount);
        Assert.Equal(50_000m, persisted.Items.Sum(i => i.DiscountAmount));
        Assert.All(persisted.Items, i => Assert.True(i.DiscountedPrice < i.UnitPrice));

        Assert.Equal(1, (await db.Discount.SingleAsync(d => d.PromotionId == promo.Id)).UsedCount);
        Assert.Single(await db.PromotionRedemptions.Where(r => r.OrderId == persisted.Id).ToListAsync());

        // Cancel releases redemption and decrements UsedCount
        await orders.CancelOrderAsync(persisted.Id);
        Assert.Equal(0, (await db.Discount.AsNoTracking().SingleAsync(d => d.PromotionId == promo.Id)).UsedCount);
        Assert.Empty(await db.PromotionRedemptions.AsNoTracking().Where(r => r.OrderId == persisted.Id).ToListAsync());

        // 2) Manual order with DiscountCode -> full return releases redemption
        var manualOrder = await orders.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = user1.Id,
            Customer = user1.FirstName,
            BranchId = "default-branch",
            DiscountCode = "ORDER50K",
            ShippingAddress = new ShippingAddressDto { AddressLine1 = "1 St", Street = "1 St", City = "Tehran", State = "Tehran", PostalCode = "111", Country = "Iran" },
            Items = new List<CreateOrderItemRequest>
            {
                new() { ProductId = prodA.Id, Quantity = 2, UnitPrice = 100_000m, TotalPrice = 200_000m }
            },
            Payments = new List<OrderPaymentSplitDto>
            {
                new() { Amount = 150_000m, Method = "cash", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" }
            }
        });

        Assert.Equal(1, (await db.Discount.AsNoTracking().SingleAsync(d => d.PromotionId == promo.Id)).UsedCount);

        await orders.CreateReturnAsync(new CreateReturnRequest
        {
            OrderId = manualOrder.Id,
            TotalRefund = 150_000m,
            Refunds = new List<OrderPaymentSplitDto>
            {
                new() { Amount = 150_000m, Method = "cash", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" }
            }
        });

        Assert.Equal(0, (await db.Discount.AsNoTracking().SingleAsync(d => d.PromotionId == promo.Id)).UsedCount);
        Assert.Empty(await db.PromotionRedemptions.AsNoTracking().Where(r => r.OrderId == manualOrder.Id).ToListAsync());
    }
}
