using System.Net;
using System.Text;
using System.Text.Json;
using Application.Configuration;
using Application.DTOs;
using Application.Interfaces;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Infrastructure.Services;
using MapsterMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace UnitTests;

public class PaymentGatewayTests
{
    private const string FrontendResultUrl = "https://shop.example.com/payment/result";
    private const string CallbackBaseUrl = "https://api.example.com";

    private static PaymentGatewaysOptions CreateGatewayOptions(string currency = "IRR", bool useSandbox = true) => new()
    {
        DefaultProvider = "zarinpal",
        ReservationMinutes = 15,
        ExpirationCheckIntervalMinutes = 2,
        Zarinpal = new ZarinpalOptions
        {
            MerchantId = "12345678-1234-1234-1234-123456789012",
            UseSandbox = useSandbox,
            CallbackBaseUrl = CallbackBaseUrl,
            FrontendResultUrl = FrontendResultUrl,
            Currency = currency,
            TimeoutSeconds = 15
        }
    };

    private static (AppDbContext Db, UnitOfWork Uow, FinanceService Finance, Mock<IBasketService> Basket, Mock<IPaymentGatewayProvider> Gateway, PaymentService Payments, OrderService Orders) CreateFixture(
        PaymentGatewaysOptions? options = null)
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new AppDbContext(dbOptions);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
        var finance = new FinanceService(uow);
        var basket = new Mock<IBasketService>();
        var cache = new Mock<IRedisCacheService>();
        var gateway = new Mock<IPaymentGatewayProvider>();
        gateway.SetupGet(g => g.ProviderKey).Returns("zarinpal");
        gateway.SetupGet(g => g.Provider).Returns(PaymentProvider.Zarinpal);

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
                BranchId = o.BranchId,
                DiscountAmount = o.DiscountAmount,
                TaxRate = o.TaxRate,
                TaxAmount = o.TaxAmount,
                ShippingAmount = o.ShippingAmount,
                TotalAmount = o.TotalAmount,
                FinalTotal = o.FinalAmount
            });
        mapper.Setup(m => m.Map<PaymentDto>(It.IsAny<Payment>()))
            .Returns((Payment p) => new PaymentDto
            {
                Id = p.Id,
                OrderId = p.OrderId,
                Amount = p.Amount,
                Status = p.Status.ToString(),
                Authority = p.Authority,
                RefId = p.RefId,
                Provider = p.Provider.ToString()
            });

        var opts = Options.Create(options ?? CreateGatewayOptions());
        var payments = new PaymentService(
            uow,
            mapper.Object,
            finance,
            new[] { gateway.Object },
            opts,
            basket.Object,
            cache.Object,
            NullLogger<PaymentService>.Instance);

        var orders = new OrderService(
            uow,
            basket.Object,
            mapper.Object,
            cache.Object,
            finance,
            payments,
            opts);

        return (db, uow, finance, basket, gateway, payments, orders);
    }

    private static async Task<(User Customer, Product Product, ProductInventoryBatch Batch, ProductStock Stock)> SeedCatalogAsync(
        AppDbContext db,
        int stockQty = 10,
        decimal costPrice = 50_000m)
    {
        var customer = new User
        {
            Id = "cust-gw-1",
            FirstName = "Neda",
            LastName = "Rahimi",
            Email = "neda@example.com",
            PhoneNumber = "09121112233",
            Username = "nedarahimi",
            PasswordHash = "",
            IsActive = true
        };
        var category = new Category { Name = "Tech", Description = "Tech" };
        var brand = new Brand { Name = "BrandG", Description = "BrandG" };
        db.Users.Add(customer);
        db.Categories.Add(category);
        db.Brands.Add(brand);
        await db.SaveChangesAsync();

        var product = new Product
        {
            Name = "Wireless Mouse",
            Description = "Mouse",
            StorageLocationNote = "",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var batch = new ProductInventoryBatch
        {
            ProductId = product.Id,
            BatchNumber = "GW-BATCH-1",
            Quantity = stockQty,
            SoldQuantity = 0,
            CostPrice = costPrice,
            SellingPrice = 200_000m,
            Currency = "IRR",
            PricingTier = "retail",
            Notes = "",
            EffectiveDate = DateTime.UtcNow.AddDays(-5)
        };
        db.InventoryBatch.Add(batch);
        await db.SaveChangesAsync();

        var stock = new ProductStock
        {
            ProductId = product.Id,
            ProductInventoryBatchId = batch.Id,
            Quantity = stockQty,
            RowVersion = new byte[] { 0, 0, 0, 1 },
            CreatedTime = DateTime.UtcNow.AddDays(-5)
        };
        db.ProductStocks.Add(stock);
        await db.SaveChangesAsync();

        return (customer, product, batch, stock);
    }

    [Fact]
    public void ZarinpalGatewayProvider_CurrencyConversion_IsDeterministicAndLossless()
    {
        Assert.Equal(100_000m, ZarinpalGatewayProvider.ConvertAmountForGateway(100_000m, FinanceCurrency.IRR, FinanceCurrency.IRR));
        Assert.Equal(10_000m, ZarinpalGatewayProvider.ConvertAmountForGateway(100_000m, FinanceCurrency.IRR, FinanceCurrency.IRT));
        Assert.Equal(250_000m, ZarinpalGatewayProvider.ConvertAmountForGateway(25_000m, FinanceCurrency.IRT, FinanceCurrency.IRR));
        Assert.Throws<InvalidOperationException>(() => ZarinpalGatewayProvider.ConvertAmountForGateway(100_005m, FinanceCurrency.IRR, FinanceCurrency.IRT));
        Assert.Throws<InvalidOperationException>(() => ZarinpalGatewayProvider.ConvertAmountForGateway(10m, FinanceCurrency.USD, FinanceCurrency.IRR));
    }

    [Fact]
    public async Task ZarinpalGatewayProvider_InitAndVerify_ConvertsTomanCurrencyAndHandlesErrorArrays()
    {
        string? capturedRequestPath = null;
        string? capturedRequestBody = null;
        var nextJson = """{"data":{"code":100,"authority":"A00000000000000000000000000123456789","fee":120},"errors":[]}""";

        var handler = new StubHttpMessageHandler(async req =>
        {
            capturedRequestPath = req.RequestUri!.ToString();
            capturedRequestBody = await req.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(nextJson, Encoding.UTF8, "application/json")
            };
        });

        var provider = new ZarinpalGatewayProvider(
            new HttpClient(handler),
            Options.Create(CreateGatewayOptions(currency: "IRT", useSandbox: true)));

        var init = await provider.InitiatePaymentAsync(new GatewayInitRequest
        {
            OrderId = "ord-1",
            PaymentId = "pay-1",
            Amount = 250_000m,
            Currency = FinanceCurrency.IRR,
            CallbackUrl = "https://api.example.com/api/payments/callback/zarinpal",
            Description = "Order ord-1"
        });

        Assert.True(init.Success);
        Assert.Equal("https://sandbox.zarinpal.com/pg/v4/payment/request.json", capturedRequestPath);
        Assert.Equal("A00000000000000000000000000123456789", init.Authority);
        Assert.Equal("https://sandbox.zarinpal.com/pg/StartPay/A00000000000000000000000000123456789", init.PaymentUrl);
        Assert.Equal(1_200m, init.Fee); // 120 IRT converted back to canonical IRR
        using (var doc = JsonDocument.Parse(capturedRequestBody!))
        {
            Assert.Equal("IRT", doc.RootElement.GetProperty("currency").GetString());
            Assert.Equal(25_000L, doc.RootElement.GetProperty("amount").GetInt64());
        }

        // Simulate verify returning code 100 with card_pan & ref_id
        nextJson = """{"data":{"code":100,"ref_id":987654321,"card_pan":"502229******5995","fee":150},"errors":[]}""";
        var verify = await provider.VerifyPaymentAsync(new GatewayVerifyRequest
        {
            OrderId = "ord-1",
            PaymentId = "pay-1",
            Authority = init.Authority!,
            ExpectedAmount = 250_000m,
            Currency = FinanceCurrency.IRR
        });
        Assert.True(verify.IsVerified);
        Assert.False(verify.AlreadyVerified);
        Assert.Equal("987654321", verify.RefId);
        Assert.Equal("502229******5995", verify.CardPanMasked);
        Assert.Equal(1_500m, verify.Fee);

        // Simulate Zarinpal returning "data": [] with errors object
        nextJson = """{"data":[],"errors":{"code":-50,"message":"Session is not valid, amounts values is not the same."}}""";
        var failed = await provider.VerifyPaymentAsync(new GatewayVerifyRequest
        {
            OrderId = "ord-1",
            PaymentId = "pay-1",
            Authority = "BAD-AUTH",
            ExpectedAmount = 250_000m,
            Currency = FinanceCurrency.IRR
        });
        Assert.False(failed.IsVerified);
        Assert.Equal("-50", failed.RawCode);

        // Confirm production endpoint URL selection
        var prodProvider = new ZarinpalGatewayProvider(
            new HttpClient(handler),
            Options.Create(CreateGatewayOptions(currency: "IRR", useSandbox: false)));
        Assert.Equal("https://payment.zarinpal.com/pg/v4/payment/", prodProvider.ApiBaseUrl);
        Assert.Equal("https://www.zarinpal.com/pg/StartPay/", prodProvider.StartPayBaseUrl);
    }

    [Fact]
    public async Task StorefrontOnlineCheckout_InitiatesGateway_ReservesStock_AndKeepsBasketUntilVerified()
    {
        var (db, _, finance, basket, gateway, _, orders) = CreateFixture();
        using var _ = db;
        var (customer, product, batch, stock) = await SeedCatalogAsync(db, stockQty: 5);

        gateway.Setup(g => g.InitiatePaymentAsync(It.IsAny<GatewayInitRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GatewayInitResult
            {
                Success = true,
                Authority = "AUTH-INIT-001",
                PaymentUrl = "https://sandbox.zarinpal.com/pg/StartPay/AUTH-INIT-001",
                Fee = 2_000m
            });

        var checkout = await orders.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "online",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 2, Price = 200_000m }
            }
        });

        Assert.Equal("AUTH-INIT-001", checkout.Authority);
        Assert.Equal("https://sandbox.zarinpal.com/pg/StartPay/AUTH-INIT-001", checkout.PaymentUrl);
        Assert.NotNull(checkout.ExpiresAt);
        Assert.InRange(checkout.ExpiresAt!.Value, DateTime.UtcNow.AddMinutes(13), DateTime.UtcNow.AddMinutes(16));

        var order = await db.Orders.Include(o => o.Payments).SingleAsync(o => o.Id == checkout.Order.Id);
        Assert.Equal(OrderStatus.PendingPayment, order.Status);
        var payment = Assert.Single(order.Payments);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(PaymentProvider.Zarinpal, payment.Provider);
        Assert.Equal("AUTH-INIT-001", payment.Authority);
        Assert.Equal(400_000m, payment.Amount);

        // Inventory reserved immediately
        Assert.Equal(3, (await db.ProductStocks.AsNoTracking().SingleAsync(s => s.Id == stock.Id)).Quantity);
        Assert.Equal(2, (await db.InventoryBatch.AsNoTracking().SingleAsync(b => b.Id == batch.Id)).SoldQuantity);

        // Basket NOT cleared before callback verification
        basket.Verify(b => b.ClearBasketAsync(It.IsAny<string>()), Times.Never);

        // No sales revenue posted yet
        Assert.Empty(await finance.GetTransactionsAsync());
    }

    [Fact]
    public async Task HandleGatewayCallback_VerifiedThenDuplicate_PostsLedgerOnceAndClearsBasket()
    {
        var (db, _, finance, basket, gateway, payments, orders) = CreateFixture();
        using var _ = db;
        var (customer, product, _, _) = await SeedCatalogAsync(db, stockQty: 5);

        gateway.Setup(g => g.InitiatePaymentAsync(It.IsAny<GatewayInitRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GatewayInitResult
            {
                Success = true,
                Authority = "AUTH-OK-001",
                PaymentUrl = "https://sandbox.zarinpal.com/pg/StartPay/AUTH-OK-001"
            });

        gateway.Setup(g => g.VerifyPaymentAsync(
                It.Is<GatewayVerifyRequest>(r => r.Authority == "AUTH-OK-001" && r.ExpectedAmount == 400_000m),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GatewayVerifyResult
            {
                IsVerified = true,
                RefId = "REF-777888",
                CardPanMasked = "603799******1234",
                Fee = 1_500m,
                RawCode = "100"
            });

        var checkout = await orders.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "online",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 2, Price = 200_000m }
            }
        });

        var first = await payments.HandleGatewayCallbackAsync("zarinpal", "AUTH-OK-001", "OK");
        Assert.True(first.Success);
        Assert.False(first.AlreadyProcessed);
        Assert.Equal("REF-777888", first.RefId);
        Assert.Equal($"{FrontendResultUrl}?orderId={checkout.Order.Id}&status=success&refId=REF-777888", first.RedirectUrl);

        var order = await db.Orders.Include(o => o.Payments).SingleAsync(o => o.Id == checkout.Order.Id);
        Assert.Equal(OrderStatus.Processing, order.Status);
        Assert.Equal(PaymentStatus.Completed, order.Payments[0].Status);
        Assert.Equal("REF-777888", order.Payments[0].RefId);
        Assert.Equal("603799******1234", order.Payments[0].CardPanMasked);
        Assert.Equal(1_500m, order.Payments[0].GatewayFee);
        Assert.NotNull(order.Payments[0].VerifiedAt);

        basket.Verify(b => b.ClearBasketAsync(customer.Id), Times.Once);

        var txs = await finance.GetTransactionsAsync();
        var tx = Assert.Single(txs);
        Assert.Equal(400_000m, tx.Amount);
        Assert.Equal("online-gateway", tx.FinanceAccountId);
        Assert.Equal("online-store-branch", tx.BranchId);

        var gatewayAccount = (await finance.GetAccountsAsync()).Single(a => a.Id == "online-gateway");
        Assert.Equal(400_000m, gatewayAccount.CurrentBalance);

        // Duplicate callback: idempotent, no second Verify call, no double-posting
        var duplicate = await payments.HandleGatewayCallbackAsync("zarinpal", "AUTH-OK-001", "OK");
        Assert.True(duplicate.Success);
        Assert.True(duplicate.AlreadyProcessed);
        Assert.Equal("REF-777888", duplicate.RefId);
        gateway.Verify(g => g.VerifyPaymentAsync(It.IsAny<GatewayVerifyRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Single(await finance.GetTransactionsAsync());
        Assert.Equal(400_000m, (await finance.GetAccountsAsync()).Single(a => a.Id == "online-gateway").CurrentBalance);
    }

    [Fact]
    public async Task HandleGatewayCallback_TamperedOrCancelled_MarksPaymentFailedAndDoesNotPost()
    {
        var (db, _, finance, basket, gateway, payments, orders) = CreateFixture();
        using var _ = db;
        var (customer, product, _, _) = await SeedCatalogAsync(db, stockQty: 5);

        var authSeq = 0;
        gateway.Setup(g => g.InitiatePaymentAsync(It.IsAny<GatewayInitRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var auth = $"AUTH-FAIL-{++authSeq}";
                return new GatewayInitResult
                {
                    Success = true,
                    Authority = auth,
                    PaymentUrl = $"https://sandbox.zarinpal.com/pg/StartPay/{auth}"
                };
            });

        gateway.Setup(g => g.VerifyPaymentAsync(
                It.Is<GatewayVerifyRequest>(r => r.Authority == "AUTH-FAIL-1"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GatewayVerifyResult
            {
                IsVerified = false,
                RawCode = "-50",
                ErrorMessage = "Amount mismatch"
            });

        // 1) Server verification fails (tampered amount)
        var order1 = await orders.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "online",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 1, Price = 200_000m }
            }
        });

        var failed = await payments.HandleGatewayCallbackAsync("zarinpal", "AUTH-FAIL-1", "OK");
        Assert.False(failed.Success);
        Assert.Equal("-50", failed.Reason);
        Assert.Contains("status=failed", failed.RedirectUrl);
        Assert.Contains("reason=-50", failed.RedirectUrl);
        Assert.Equal(OrderStatus.PaymentFailed, (await db.Orders.SingleAsync(o => o.Id == order1.Order.Id)).Status);
        Assert.Equal(PaymentStatus.Failed, (await db.Payments.SingleAsync(p => p.OrderId == order1.Order.Id)).Status);
        Assert.Empty(await finance.GetTransactionsAsync());
        basket.Verify(b => b.ClearBasketAsync(It.IsAny<string>()), Times.Never);

        // 2) User cancels at gateway (Status=NOK) -> never calls VerifyPaymentAsync
        var order2 = await orders.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "online",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 1, Price = 200_000m }
            }
        });

        var cancelled = await payments.HandleGatewayCallbackAsync("zarinpal", "AUTH-FAIL-2", "NOK");
        Assert.False(cancelled.Success);
        Assert.Equal("cancelled", cancelled.Reason);
        Assert.Equal(OrderStatus.PaymentFailed, (await db.Orders.SingleAsync(o => o.Id == order2.Order.Id)).Status);
        gateway.Verify(g => g.VerifyPaymentAsync(It.Is<GatewayVerifyRequest>(r => r.Authority == "AUTH-FAIL-2"), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task RetryAndStatus_EnforceOwnership_AndIssueFreshSession()
    {
        var (db, _, _, _, gateway, payments, orders) = CreateFixture();
        using var _ = db;
        var (customer, product, _, _) = await SeedCatalogAsync(db, stockQty: 5);

        var seq = 0;
        gateway.Setup(g => g.InitiatePaymentAsync(It.IsAny<GatewayInitRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var auth = $"AUTH-RETRY-{++seq}";
                return new GatewayInitResult
                {
                    Success = true,
                    Authority = auth,
                    PaymentUrl = $"https://sandbox.zarinpal.com/pg/StartPay/{auth}"
                };
            });

        var checkout = await orders.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "online",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 1, Price = 200_000m }
            }
        });

        // Different user forbidden
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            payments.RetryOrderPaymentAsync(checkout.Order.Id, "other-user"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            payments.GetOrderPaymentStatusAsync(checkout.Order.Id, "other-user"));

        // Fail initial attempt
        await payments.HandleGatewayCallbackAsync("zarinpal", "AUTH-RETRY-1", "NOK");

        var failedStatus = await payments.GetOrderPaymentStatusAsync(checkout.Order.Id, customer.Id);
        Assert.Equal(nameof(OrderStatus.PaymentFailed), failedStatus.OrderStatus);
        Assert.Equal(nameof(PaymentStatus.Failed), failedStatus.PaymentStatus);
        Assert.True(failedStatus.CanRetry);

        // Retry creates fresh payment session and transitions back to PendingPayment
        var retry = await payments.RetryOrderPaymentAsync(checkout.Order.Id, customer.Id);
        Assert.Equal("AUTH-RETRY-2", retry.Authority);
        Assert.Equal("https://sandbox.zarinpal.com/pg/StartPay/AUTH-RETRY-2", retry.PaymentUrl);
        Assert.Equal(OrderStatus.PendingPayment, (await db.Orders.SingleAsync(o => o.Id == checkout.Order.Id)).Status);

        // Complete retry payment -> CanRetry becomes false and subsequent retry rejected
        gateway.Setup(g => g.VerifyPaymentAsync(
                It.Is<GatewayVerifyRequest>(r => r.Authority == "AUTH-RETRY-2"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GatewayVerifyResult { IsVerified = true, RefId = "REF-RETRY-OK" });

        await payments.HandleGatewayCallbackAsync("zarinpal", "AUTH-RETRY-2", "OK");

        var paidStatus = await payments.GetOrderPaymentStatusAsync(checkout.Order.Id, customer.Id);
        Assert.Equal(nameof(OrderStatus.Processing), paidStatus.OrderStatus);
        Assert.Equal(nameof(PaymentStatus.Completed), paidStatus.PaymentStatus);
        Assert.Equal("REF-RETRY-OK", paidStatus.RefId);
        Assert.NotNull(paidStatus.PaidAt);
        Assert.False(paidStatus.CanRetry);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            payments.RetryOrderPaymentAsync(checkout.Order.Id, customer.Id));
    }

    [Fact]
    public async Task ExpiredOrderReservationWorker_CancelsExpiredOrder_RestoresStockAndReleasesPromotion()
    {
        var (db, _, finance, _, gateway, _, orders) = CreateFixture();
        using var _ = db;
        var (customer, product, batch, stock) = await SeedCatalogAsync(db, stockQty: 10, costPrice: 50_000m);

        var promotion = new Promotion
        {
            Name = "Save 10%",
            Description = "10% off",
            Code = "SAVE10",
            IsEnabled = true,
            StartDate = DateTime.UtcNow.AddDays(-1),
            EndDate = DateTime.UtcNow.AddDays(10)
        };
        db.Promotions.Add(promotion);
        await db.SaveChangesAsync();

        var discount = new Discount
        {
            PromotionId = promotion.Id,
            Type = DiscountType.Percentage,
            Value = 10m,
            MaxUsage = 5,
            UsedCount = 0
        };
        db.Discount.Add(discount);
        await db.SaveChangesAsync();

        var seq = 0;
        gateway.Setup(g => g.InitiatePaymentAsync(It.IsAny<GatewayInitRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                var auth = $"AUTH-EXP-{++seq}";
                return new GatewayInitResult
                {
                    Success = true,
                    Authority = auth,
                    PaymentUrl = $"https://sandbox.zarinpal.com/pg/StartPay/{auth}"
                };
            });

        // Expired order using promotion SAVE10
        var expiredCheckout = await orders.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "online",
            PromotionCode = "SAVE10",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 3, Price = 200_000m }
            }
        });

        // Active (non-expired) order must not be touched
        var activeCheckout = await orders.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "online",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 2, Price = 200_000m }
            }
        });

        Assert.Equal(5, (await db.ProductStocks.AsNoTracking().SingleAsync(s => s.Id == stock.Id)).Quantity);
        Assert.Equal(5, (await db.InventoryBatch.AsNoTracking().SingleAsync(b => b.Id == batch.Id)).SoldQuantity);
        Assert.Equal(1, (await db.Discount.AsNoTracking().SingleAsync(d => d.Id == discount.Id)).UsedCount);
        Assert.Single(await db.OrderPromotion.AsNoTracking().Where(op => op.OrderId == expiredCheckout.Order.Id).ToListAsync());

        // Expire the first order's payment
        var expiredPayment = await db.Payments.AsTracking().SingleAsync(p => p.OrderId == expiredCheckout.Order.Id);
        expiredPayment.ExpiresAt = DateTime.UtcNow.AddMinutes(-5);
        await db.SaveChangesAsync();

        var services = new ServiceCollection();
        services.AddScoped<IOrderService>(_ => orders);
        using var sp = services.BuildServiceProvider();

        var worker = new ExpiredOrderReservationWorker(
            sp.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ExpiredOrderReservationWorker>.Instance,
            Options.Create(CreateGatewayOptions()));

        var released = await worker.RunOnceSafeAsync(CancellationToken.None);
        Assert.Equal(1, released);

        var expiredOrderAfter = await db.Orders.Include(o => o.Payments).SingleAsync(o => o.Id == expiredCheckout.Order.Id);
        Assert.Equal(OrderStatus.Cancelled, expiredOrderAfter.Status);
        Assert.Equal(PaymentStatus.Failed, expiredOrderAfter.Payments[0].Status);

        var activeOrderAfter = await db.Orders.SingleAsync(o => o.Id == activeCheckout.Order.Id);
        Assert.Equal(OrderStatus.PendingPayment, activeOrderAfter.Status);

        // Stock and batch restored for the 3 expired units (10 - 2 still reserved = 8)
        Assert.Equal(8, (await db.ProductStocks.AsNoTracking().SingleAsync(s => s.Id == stock.Id)).Quantity);
        Assert.Equal(2, (await db.InventoryBatch.AsNoTracking().SingleAsync(b => b.Id == batch.Id)).SoldQuantity);

        // Promotion usage released and join row deleted
        Assert.Equal(0, (await db.Discount.AsNoTracking().SingleAsync(d => d.Id == discount.Id)).UsedCount);
        Assert.Empty(await db.OrderPromotion.AsNoTracking().Where(op => op.OrderId == expiredCheckout.Order.Id).ToListAsync());

        // COGS reversal posted for expired order (3 * 50,000 = 150,000)
        var reversalJe = await db.JournalEntries
            .Include(j => j.Lines)
            .ThenInclude(l => l.LedgerAccount)
            .SingleAsync(j => j.SourceDocumentType == FinanceSourceDocumentType.InventoryAdjustment
                              && j.SourceDocumentId == expiredCheckout.Order.Id
                              && j.Description != null
                              && j.Description.Contains("reversal"));
        Assert.Equal(150_000m, reversalJe.Lines.Single(l => l.LedgerAccount!.Code == "1300").DebitAmount);
        Assert.Equal(150_000m, reversalJe.Lines.Single(l => l.LedgerAccount!.Code == "5300").CreditAmount);

        // Verify trial balance reflects only active order COGS (2 * 50,000 = 100,000)
        var trial = await finance.GetTrialBalanceAsync();
        Assert.Equal(100_000m, trial.Single(t => t.AccountCode == "5300").ClosingDebit);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request);
    }
}
