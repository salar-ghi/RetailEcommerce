using System.Reflection;
using System.Security.Claims;
using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Application.Interfaces;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Presentation.Controllers;
using Presentation.Helpers;
using Xunit;

namespace UnitTests;

public class SecurityHardeningTests
{
    private static (AppDbContext Db, FinanceService Finance, Mock<ICurrentUserService> CurrentUser, OrderService Orders) CreateOrderFixture()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new AppDbContext(options);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
        var finance = new FinanceService(uow);
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.SetupGet(c => c.Claims).Returns(Array.Empty<Claim>());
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
                TotalAmount = o.TotalAmount,
                FinalTotal = o.FinalAmount,
                TaxAmount = o.TaxAmount
            });
        var orders = new OrderService(
            uow,
            new Mock<IBasketService>().Object,
            mapper.Object,
            new Mock<IRedisCacheService>().Object,
            finance,
            paymentService: null,
            gatewayOptions: null,
            promotionService: null,
            currentUserService: currentUser.Object);

        return (db, finance, currentUser, orders);
    }

    private static async Task<(User Customer, User OperatorNoOverride, User OperatorWithOverride, Product Product)> SeedOrderSecurityDataAsync(AppDbContext db)
    {
        var customer = new User { Id = "cust-sec-1", FirstName = "C", LastName = "1", Email = "c@ex.com", PhoneNumber = "09120001111", Username = "custsec1", PasswordHash = "", IsActive = true };
        var noOverride = new User { Id = "op-no", FirstName = "Op", LastName = "No", Email = "no@ex.com", PhoneNumber = "09120002222", Username = "opno", PasswordHash = "", IsActive = true };
        var withOverride = new User { Id = "op-yes", FirstName = "Op", LastName = "Yes", Email = "yes@ex.com", PhoneNumber = "09120003333", Username = "opyes", PasswordHash = "", IsActive = true };
        var category = new Category { Name = "SecCat", Description = "Cat" };
        var brand = new Brand { Name = "SecBrand", Description = "Brand" };
        db.Users.AddRange(customer, noOverride, withOverride);
        db.Categories.Add(category);
        db.Brands.Add(brand);
        await db.SaveChangesAsync();

        db.UserPermissions.Add(new UserPermission { UserId = withOverride.Id, PermissionKey = PermissionCatalog.OrdersOverridePrice });

        var product = new Product { Name = "Laptop", Description = "Dev", StorageLocationNote = "", CategoryId = category.Id, BrandId = brand.Id, IsActive = true };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var batch = new ProductInventoryBatch { ProductId = product.Id, BatchNumber = "SEC-B1", Quantity = 10, CostPrice = 100_000m, SellingPrice = 200_000m, Currency = "IRR", PricingTier = "retail", Notes = "", EffectiveDate = DateTime.UtcNow.AddDays(-1) };
        db.InventoryBatch.Add(batch);
        await db.SaveChangesAsync();

        db.ProductStocks.Add(new ProductStock { ProductId = product.Id, ProductInventoryBatchId = batch.Id, Quantity = 10, RowVersion = new byte[] { 1 }, CreatedTime = DateTime.UtcNow });
        await db.SaveChangesAsync();

        return (customer, noOverride, withOverride, product);
    }

    [Fact]
    public void Controllers_EnforceAuthorizePermissionsAndAnonymousBoundaries()
    {
        var protectedControllers = new[]
        {
            typeof(FinanceController),
            typeof(PromotionController),
            typeof(AnalyticsController),
            typeof(OrderController),
            typeof(PaymentsController),
            typeof(ProductController),
            typeof(InventoryController),
            typeof(BannerController),
            typeof(BrandController),
            typeof(CategoryController),
            typeof(AttributeController),
            typeof(TagController)
        };

        foreach (var ctrl in protectedControllers)
        {
            Assert.NotNull(ctrl.GetCustomAttribute<AuthorizeAttribute>());
        }

        // Every FinanceController action requires explicit Finance.* permission
        foreach (var action in GetActionMethods(typeof(FinanceController)))
        {
            var attr = action.GetCustomAttribute<RequirePermissionAttribute>();
            Assert.True(attr != null, $"FinanceController.{action.Name} missing [RequirePermission]");
            Assert.All(attr!.AcceptedPermissions, p => Assert.StartsWith("finance.", p));
        }

        // AnalyticsController requires dashboard permissions
        Assert.NotNull(typeof(AnalyticsController).GetCustomAttribute<RequirePermissionAttribute>());

        // PromotionController: only GetActivePromotions & CalculateDiscount allow anonymous + rate limiting
        foreach (var action in GetActionMethods(typeof(PromotionController)))
        {
            var isAnon = action.GetCustomAttribute<AllowAnonymousAttribute>() != null;
            if (action.Name is nameof(PromotionController.GetActivePromotions) or nameof(PromotionController.CalculateDiscount))
            {
                Assert.True(isAnon, $"PromotionController.{action.Name} should allow anonymous");
                Assert.NotNull(action.GetCustomAttribute<EnableRateLimitingAttribute>());
            }
            else
            {
                Assert.False(isAnon, $"PromotionController.{action.Name} must not allow anonymous");
                Assert.NotNull(action.GetCustomAttribute<RequirePermissionAttribute>());
            }
        }

        // PaymentsController: only Callback allows anonymous; CreatePayment requires permission
        foreach (var action in GetActionMethods(typeof(PaymentsController)))
        {
            var isAnon = action.GetCustomAttribute<AllowAnonymousAttribute>() != null;
            Assert.Equal(action.Name == nameof(PaymentsController.Callback), isAnon);
        }
        Assert.NotNull(typeof(PaymentsController).GetMethod(nameof(PaymentsController.CreatePayment))!.GetCustomAttribute<RequirePermissionAttribute>());

        // All POST/PUT/PATCH/DELETE actions on catalog & inventory controllers require [RequirePermission]
        var mutationControllers = new[]
        {
            typeof(ProductController),
            typeof(InventoryController),
            typeof(BannerController),
            typeof(BrandController),
            typeof(CategoryController),
            typeof(AttributeController),
            typeof(TagController)
        };

        foreach (var ctrl in mutationControllers)
        {
            foreach (var action in GetActionMethods(ctrl))
            {
                var isMutation = action.GetCustomAttributes<HttpMethodAttribute>()
                    .Any(a => a.HttpMethods.Any(m => m is "POST" or "PUT" or "PATCH" or "DELETE"));
                if (isMutation)
                {
                    Assert.False(action.GetCustomAttribute<AllowAnonymousAttribute>() != null, $"{ctrl.Name}.{action.Name} mutation must not be anonymous");
                    var isCustomerSelfServiceReview =
                        ctrl == typeof(ProductController) &&
                        action.Name is nameof(ProductController.SubmitCustomerReviewForProduct) or nameof(ProductController.AddReview);
                    if (isCustomerSelfServiceReview)
                    {
                        Assert.NotNull(action.GetCustomAttribute<AuthorizeAttribute>());
                        continue;
                    }
                    Assert.True(action.GetCustomAttribute<RequirePermissionAttribute>() != null, $"{ctrl.Name}.{action.Name} mutation missing [RequirePermission]");
                }
            }
        }
    }

    [Fact]
    public async Task StorefrontOrder_IgnoresClientPrice_AndUsesDatabaseCatalogPrice()
    {
        var (db, finance, _, orders) = CreateOrderFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();
        var (customer, _, _, product) = await SeedOrderSecurityDataAsync(db);

        // Client attempts to buy 200,000 IRR item for 1 IRR
        var dto = await orders.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "cash",
            TaxRate = 0.10m,
            ShippingAmount = 10_000m,
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 2, Price = 1m }
            }
        });

        var persisted = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == dto.Order.Id);
        Assert.Equal(200_000m, persisted.Items.Single().UnitPrice);
        Assert.Equal(400_000m, persisted.NetSubtotal);
        Assert.Equal(40_000m, persisted.TaxAmount);
        Assert.Equal(450_000m, persisted.FinalAmount);
    }

    [Fact]
    public async Task ManualOrder_PriceOverride_RequiresPermissionAndWritesAuditLog()
    {
        var (db, finance, currentUser, orders) = CreateOrderFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();
        var (customer, noOverride, withOverride, product) = await SeedOrderSecurityDataAsync(db);

        var request = new CreateManualOrderRequest
        {
            CustomerId = customer.Id,
            Customer = customer.FirstName,
            BranchId = "default-branch",
            ShippingAddress = new ShippingAddressDto { AddressLine1 = "1", Street = "1", City = "Tehran", State = "Tehran", PostalCode = "1", Country = "Iran" },
            Items = new List<CreateOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 1, UnitPrice = 150_000m, TotalPrice = 150_000m }
            },
            Payments = new List<OrderPaymentSplitDto>()
        };

        // Operator without Orders.OverridePrice is blocked
        currentUser.SetupGet(c => c.UserId).Returns(noOverride.Id);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => orders.CreateManualOrderAsync(request));
        Assert.Empty(await db.FinancialAuditLogs.ToListAsync());

        // Operator with Orders.OverridePrice succeeds and writes audit log
        currentUser.SetupGet(c => c.UserId).Returns(withOverride.Id);
        var created = await orders.CreateManualOrderAsync(request);

        var persisted = await db.Orders.Include(o => o.Items).SingleAsync(o => o.Id == created.Id);
        Assert.Equal(150_000m, persisted.Items.Single().UnitPrice);

        var audit = Assert.Single(await db.FinancialAuditLogs.Where(a => a.EntityName == "OrderPriceOverride").ToListAsync());
        Assert.Equal(created.Id, audit.EntityId);
        Assert.Equal("OverridePrice", audit.Action);
        Assert.Equal(withOverride.Id, audit.CreatedBy);
        Assert.Contains("200000", audit.BeforeJson);
        Assert.Contains("150000", audit.AfterJson);
    }

    [Fact]
    public async Task PaymentService_RejectsManualCompletionOfOnlineGatewayPayment()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var db = new AppDbContext(options);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
        var finance = new FinanceService(uow);
        var mapper = new Mock<IMapper>();
        mapper.Setup(m => m.Map<Payment>(It.IsAny<PaymentDto>()))
            .Returns(new Payment { OrderId = "o1", Method = PaymentMethod.OnlineGateway, Status = PaymentStatus.Completed, Amount = 1000m });

        var service = new PaymentService(uow, mapper.Object, finance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreatePaymentAsync(new PaymentDto
        {
            OrderId = "o1",
            PaymentMethod = "online_gateway",
            Status = "completed",
            Amount = 1000m
        }));
    }

    [Fact]
    public void AppSettings_ContainsNoHardcodedSecretsOrProductionIps()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "External", "Presentation", "appsettings.json")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        var text = File.ReadAllText(Path.Combine(dir!.FullName, "src", "External", "Presentation", "appsettings.json"));
        Assert.DoesNotContain("185.53.141.74", text);
        Assert.DoesNotContain("1234512345", text);
        Assert.DoesNotContain("As12345678", text);
        Assert.DoesNotContain("salarModulesAppsEcommerce", text);
        Assert.Contains("ConnectionStrings__DefaultConnection", text);
        Assert.Contains("ConnectionStrings__RedisConnection", text);
        Assert.Contains("Jwt__Key", text);
    }

    private static IEnumerable<MethodInfo> GetActionMethods(Type controllerType) =>
        controllerType.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any());
}
