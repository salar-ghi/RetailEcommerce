using System.Diagnostics;
using Application.Configuration;
using Application.DTOs;
using Application.Interfaces;
using Application.Services;
using Mapster;
using MapsterMapper;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace UnitTests;

public class OrderFinanceServiceTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly FinanceService _financeService;
    private readonly OrderService _orderService;
    private readonly ITestOutputHelper _output;

    public OrderFinanceServiceTests(ITestOutputHelper output)
    {
        _output = output;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);

        var mockCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockCache.Object);

        _financeService = new FinanceService(_unitOfWork);

        var mockBasket = new Mock<IBasketService>();
        var mockMapper = new Mock<IMapper>();
        mockMapper.Setup(m => m.Map<ShippingAddress>(It.IsAny<ShippingAddressDto>()))
            .Returns((ShippingAddressDto dto) => new ShippingAddress
            {
                AddressLine1 = dto.AddressLine1 ?? "",
                Street = dto.Street ?? "",
                City = dto.City ?? "",
                State = dto.State ?? "",
                PostalCode = dto.PostalCode ?? "",
                Country = dto.Country ?? ""
            });
        mockMapper.Setup(m => m.Map<OrderDto>(It.IsAny<Order>()))
            .Returns((Order o) => new OrderDto
            {
                Id = o.Id,
                CustomerId = o.CustomerId,
                DiscountAmount = o.DiscountAmount,
                TaxRate = o.TaxRate,
                TaxAmount = o.TaxAmount,
                ShippingAmount = o.ShippingAmount,
                TotalAmount = o.TotalAmount,
                FinalTotal = o.FinalAmount,
                BranchId = o.BranchId
            });

        var mockRedis = new Mock<IRedisCacheService>();

        _orderService = new OrderService(_unitOfWork, mockBasket.Object, mockMapper.Object, mockRedis.Object, _financeService);
    }

    [Fact]
    public async Task EnsureDefaultsAsync_BatchInsertsDefaultChartOfAccountsCorrectly()
    {
        // Act
        await _financeService.EnsureDefaultsAsync();

        // Assert
        var accounts = await _financeService.GetChartOfAccountsAsync();
        Assert.Equal(14, accounts.Count);

        // Calling it again should be idempotent and not attempt re-adding existing codes
        await _financeService.EnsureDefaultsAsync();
        var accountsAfterSecondCall = await _financeService.GetChartOfAccountsAsync();
        Assert.Equal(14, accountsAfterSecondCall.Count);
    }

    [Fact]
    public async Task CreateManualOrder_WithMultiplePaymentSplits_BatchSyncsToFinanceCorrectly()
    {
        // Arrange
        await _financeService.EnsureDefaultsAsync();

        var customer = new User
        {
            Id = "cust-100",
            FirstName = "John",
            LastName = "Doe",
            Email = "john@example.com",
            PhoneNumber = "1234567890",
            Username = "johndoe",
            PasswordHash = "",
            IsActive = true
        };
        _dbContext.Users.Add(customer);

        var product = new Product
        {
            Id = 1L,
            Name = "Test Item",
            Description = "Desc",
            StorageLocationNote = "",
            IsActive = true
        };
        _dbContext.Products.Add(product);
        _dbContext.ProductUnitPrices.Add(new ProductUnitPrice { ProductId = 1L, Price = 100m, Currency = "IRR" });

        _dbContext.ProductStocks.Add(new ProductStock
        {
            Id = 1L,
            ProductId = 1L,
            Quantity = 100,
            RowVersion = new byte[] { 0, 0, 0, 1 },
            CreatedTime = DateTime.UtcNow
        });

        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var request = new CreateManualOrderRequest
        {
            CustomerId = customer.Id,
            Customer = customer.FirstName,
            DiscountAmount = 0m,
            FinalTotal = 300m,
            Notes = "",
            ShippingAddress = new ShippingAddressDto
            {
                AddressLine1 = "123 Main St",
                Street = "123 Main St",
                City = "Tehran",
                State = "Tehran",
                PostalCode = "12345",
                Country = "Iran"
            },
            Items = new List<CreateOrderItemRequest>
            {
                new CreateOrderItemRequest { ProductId = 1L, Quantity = 3, UnitPrice = 100m, TotalPrice = 300m }
            },
            Payments = new List<OrderPaymentSplitDto>
            {
                new OrderPaymentSplitDto { Amount = 100m, Method = "cash", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" },
                new OrderPaymentSplitDto { Amount = 100m, Method = "card", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" },
                new OrderPaymentSplitDto { Amount = 100m, Method = "bank_transfer", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" }
            }
        };

        // Act
        var result = await _orderService.CreateManualOrderAsync(request);

        // Assert
        var transactions = await _financeService.GetTransactionsAsync();
        Assert.Equal(3, transactions.Count);
        Assert.All(transactions, tx => Assert.Equal(FinancialTransactionStatus.Completed, tx.Status));
        Assert.All(transactions, tx => Assert.NotNull(tx.JournalEntryId));
        Assert.All(transactions, tx => Assert.Equal(100m, tx.Amount));
        Assert.All(transactions, tx => Assert.False(string.IsNullOrWhiteSpace(tx.PaymentId)));
        Assert.All(transactions, tx => Assert.False(string.IsNullOrWhiteSpace(tx.IdempotencyKey)));
        Assert.Equal(3, transactions.Select(t => t.PaymentId).Distinct().Count());

        var cashAfter = (await _financeService.GetAccountsAsync()).First(a => a.Id == "default-cash");
        Assert.Equal(300m, cashAfter.CurrentBalance);
    }

    [Fact]
    public async Task RecordOrderPaymentsAsync_BenchmarkBatchVsSequential()
    {
        // Arrange
        await _financeService.EnsureDefaultsAsync();

        var product = new Product
        {
            Id = 2L,
            Name = "Test Item 2",
            Description = "Desc",
            StorageLocationNote = "",
            IsActive = true
        };
        _dbContext.Products.Add(product);

        var orderId = Guid.NewGuid().ToString();
        var order = new Order
        {
            Id = orderId,
            CustomerId = "cust-10",
            CreatedTime = DateTime.UtcNow,
            RowVersion = new byte[] { 0, 0, 0, 1 },
            ShippingAddress = new ShippingAddress
            {
                AddressLine1 = "123 Main St",
                Street = "123 Main St",
                City = "Tehran",
                State = "Tehran",
                PostalCode = "12345",
                Country = "Iran"
            },
            Items = new List<OrderItem>
            {
                new OrderItem { ProductId = 2L, Quantity = 5, UnitPrice = 100m }
            }
        };
        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        int splitCount = 20;
        var requests = Enumerable.Range(1, splitCount).Select(i => new RecordOrderFinanceDto
        {
            OrderId = order.Id,
            Amount = 25m,
            Currency = FinanceCurrency.IRR,
            PaymentId = $"pay-{i}",
            IdempotencyKey = $"idem-{order.Id}-{i}",
            FinanceAccountId = "default-cash",
            BranchId = "default-branch",
            PaymentMethod = FinancePaymentMethod.Cash,
            CounterpartyId = order.CustomerId
        }).ToList();

        // Benchmark Batch Execution
        var sw = Stopwatch.StartNew();
        var batchResults = await _financeService.RecordOrderPaymentsAsync(requests);
        sw.Stop();
        var batchTimeMs = sw.ElapsedMilliseconds;

        _output.WriteLine($"Batch RecordOrderPaymentsAsync for {splitCount} splits took: {batchTimeMs} ms ({sw.Elapsed.TotalMicroseconds} us)");

        Assert.Equal(splitCount, batchResults.Count);
        Assert.Equal(500m, batchResults.Sum(r => r.Amount));
        Assert.Equal(splitCount, batchResults.Select(r => r.Code).Distinct().Count());
    }

    [Fact]
    public async Task CreateManualOrder_AndReturn_PostsExactFifoCogsAndReversal()
    {
        await _financeService.EnsureDefaultsAsync();

        var customer = new User
        {
            Id = "cust-fifo-1",
            FirstName = "Ali",
            LastName = "Karimi",
            Email = "ali@example.com",
            PhoneNumber = "09120000002",
            Username = "alikarimi",
            PasswordHash = "",
            IsActive = true
        };
        var category = new Category { Name = "Coffee", Description = "Coffee" };
        var brand = new Brand { Name = "RoastCo", Description = "RoastCo" };
        _dbContext.Users.Add(customer);
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Id = 50L,
            Name = "Espresso Beans",
            Description = "1kg",
            StorageLocationNote = "",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true
        };
        _dbContext.Products.Add(product);

        var batch1 = new ProductInventoryBatch
        {
            ProductId = product.Id,
            BatchNumber = "FIFO-1",
            Quantity = 3,
            SoldQuantity = 0,
            CostPrice = 40_000m,
            SellingPrice = 100_000m,
            Currency = "IRR",
            PricingTier = "retail",
            Notes = "",
            EffectiveDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var batch2 = new ProductInventoryBatch
        {
            ProductId = product.Id,
            BatchNumber = "FIFO-2",
            Quantity = 5,
            SoldQuantity = 0,
            CostPrice = 70_000m,
            SellingPrice = 100_000m,
            Currency = "IRR",
            PricingTier = "retail",
            Notes = "",
            EffectiveDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        _dbContext.InventoryBatch.AddRange(batch1, batch2);
        await _dbContext.SaveChangesAsync();

        _dbContext.ProductStocks.AddRange(
            new ProductStock { ProductId = product.Id, ProductInventoryBatchId = batch1.Id, Quantity = 3, RowVersion = new byte[] { 0, 0, 0, 1 }, CreatedTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new ProductStock { ProductId = product.Id, ProductInventoryBatchId = batch2.Id, Quantity = 5, RowVersion = new byte[] { 0, 0, 0, 2 }, CreatedTime = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc) }
        );
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        // Sell 5 units: 3 @ 40k + 2 @ 70k = 260,000 COGS
        var orderDto = await _orderService.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = customer.Id,
            Customer = customer.FirstName,
            BranchId = "default-branch",
            FinalTotal = 500_000m,
            ShippingAddress = new ShippingAddressDto { AddressLine1 = "1 St", Street = "1 St", City = "Tehran", State = "Tehran", PostalCode = "12345", Country = "Iran" },
            Items = new List<CreateOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 5, UnitPrice = 100_000m, TotalPrice = 500_000m }
            },
            Payments = new List<OrderPaymentSplitDto>
            {
                new() { Amount = 500_000m, Method = "cash", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" }
            }
        });

        var cogsJe = await _dbContext.JournalEntries
            .Include(j => j.Lines)
            .ThenInclude(l => l.LedgerAccount)
            .SingleAsync(j => j.SourceDocumentType == FinanceSourceDocumentType.InventoryAdjustment && j.SourceDocumentId == orderDto.Id);

        Assert.Equal(260_000m, cogsJe.Lines.Single(l => l.LedgerAccount!.Code == "5300").DebitAmount);
        Assert.Equal(260_000m, cogsJe.Lines.Single(l => l.LedgerAccount!.Code == "1300").CreditAmount);

        var loadedOrder = await _dbContext.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderDto.Id);
        var orderItem = Assert.Single(loadedOrder.Items);

        // Return 2 units -> LIFO restoration hits batch2 first: 2 @ 70k = 140,000 reversal
        await _orderService.CreateReturnAsync(new CreateReturnRequest
        {
            OrderId = orderDto.Id,
            TotalRefund = 200_000m,
            Items = new List<ReturnItemDto>
            {
                new() { OrderItemId = orderItem.Id, ProductId = product.Id, ProductName = product.Name, Quantity = 2, UnitPrice = 100_000m, Reason = "damaged" }
            },
            Refunds = new List<OrderPaymentSplitDto>
            {
                new() { Amount = 200_000m, Method = "cash", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" }
            }
        });

        var reversalJe = await _dbContext.JournalEntries
            .Include(j => j.Lines)
            .ThenInclude(l => l.LedgerAccount)
            .SingleAsync(j => j.SourceDocumentType == FinanceSourceDocumentType.InventoryAdjustment
                              && j.SourceDocumentId == orderDto.Id
                              && j.Description != null
                              && j.Description.Contains("reversal"));

        Assert.Equal(140_000m, reversalJe.Lines.Single(l => l.LedgerAccount!.Code == "1300").DebitAmount);
        Assert.Equal(140_000m, reversalJe.Lines.Single(l => l.LedgerAccount!.Code == "5300").CreditAmount);

        var updatedBatch1 = await _dbContext.InventoryBatch.SingleAsync(b => b.Id == batch1.Id);
        var updatedBatch2 = await _dbContext.InventoryBatch.SingleAsync(b => b.Id == batch2.Id);
        Assert.Equal(3, updatedBatch1.SoldQuantity);
        Assert.Equal(0, updatedBatch2.SoldQuantity);

        var income = await _financeService.GetIncomeStatementAsync(branchId: "default-branch");
        Assert.Equal(500_000m, income.GrossSales);
        Assert.Equal(200_000m, income.SalesReturns);
        Assert.Equal(300_000m, income.NetSales);
        Assert.Equal(120_000m, income.COGS);
        Assert.Equal(180_000m, income.GrossProfit);
    }

    [Fact]
    public async Task CreateManualOrder_WithMixedCashAndCreditSplits_CreatesReceivableAndEnforcesOverpaymentGuard()
    {
        await _financeService.EnsureDefaultsAsync();

        var customer = new User
        {
            Id = "cust-mixed-1",
            FirstName = "Mina",
            LastName = "Nouri",
            Email = "mina@example.com",
            PhoneNumber = "09120000003",
            Username = "minanouri",
            PasswordHash = "",
            IsActive = true
        };
        var category = new Category { Name = "Books", Description = "Books" };
        var brand = new Brand { Name = "PressA", Description = "PressA" };
        _dbContext.Users.Add(customer);
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Id = 60L,
            Name = "Novel",
            Description = "Hardcover",
            StorageLocationNote = "",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true
        };
        _dbContext.Products.Add(product);
        _dbContext.ProductUnitPrices.Add(new ProductUnitPrice { ProductId = product.Id, Price = 100_000m, Currency = "IRR" });
        _dbContext.ProductStocks.Add(new ProductStock
        {
            ProductId = product.Id,
            Quantity = 10,
            RowVersion = new byte[] { 0, 0, 0, 1 },
            CreatedTime = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var orderDto = await _orderService.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = customer.Id,
            Customer = customer.FirstName,
            BranchId = "default-branch",
            FinalTotal = 500_000m,
            ShippingAddress = new ShippingAddressDto { AddressLine1 = "2 St", Street = "2 St", City = "Tehran", State = "Tehran", PostalCode = "12345", Country = "Iran" },
            Items = new List<CreateOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 5, UnitPrice = 100_000m, TotalPrice = 500_000m }
            },
            Payments = new List<OrderPaymentSplitDto>
            {
                new() { Amount = 200_000m, Method = "cash", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" },
                new() { Amount = 300_000m, Method = "credit", Status = PaymentStatus.Completed, DueDate = DateTime.UtcNow.AddDays(30), BranchId = "default-branch" }
            }
        });

        var txs = await _financeService.GetTransactionsAsync(branchId: "default-branch");
        Assert.Single(txs);
        Assert.Equal(200_000m, txs[0].Amount);

        var receivables = await _financeService.GetReceivablesAsync(customerId: customer.Id);
        var receivable = Assert.Single(receivables);
        Assert.Equal(orderDto.Id, receivable.OrderId);
        Assert.Equal(300_000m, receivable.OriginalAmount);
        Assert.Equal(CustomerReceivableStatus.Open, receivable.Status);

        var arJe = await _dbContext.JournalEntries
            .Include(j => j.Lines)
            .ThenInclude(l => l.LedgerAccount)
            .SingleAsync(j => j.Id == receivable.JournalEntryId);
        Assert.Equal(300_000m, arJe.Lines.Single(l => l.LedgerAccount!.Code == "1200").DebitAmount);
        Assert.Equal(300_000m, arJe.Lines.Single(l => l.LedgerAccount!.Code == "4000").CreditAmount);

        // Overpayment guard must sum cash + credit receivables combined
        await Assert.ThrowsAsync<InvalidOperationException>(() => _financeService.RecordOrderPaymentsAsync(new[]
        {
            new RecordOrderFinanceDto
            {
                OrderId = orderDto.Id,
                Amount = 1m,
                Currency = FinanceCurrency.IRR,
                PaymentId = "extra-pay",
                FinanceAccountId = "default-cash",
                BranchId = "default-branch",
                PaymentMethod = FinancePaymentMethod.Cash,
                CounterpartyId = customer.Id
            }
        }));
    }

    [Fact]
    public async Task CreateManualOrder_WithVatShippingAndTaxExemptItems_SplitsRevenueJournalAccurately()
    {
        await _financeService.EnsureDefaultsAsync();

        var customer = new User
        {
            Id = "cust-vat-1",
            FirstName = "Reza",
            LastName = "Moradi",
            Email = "reza@example.com",
            PhoneNumber = "09120000004",
            Username = "rezamoradi",
            PasswordHash = "",
            IsActive = true
        };
        var taxableCategory = new Category { Name = "Appliances", Description = "Taxable", IsTaxExempt = false };
        var exemptCategory = new Category { Name = "Staples", Description = "Tax Exempt Category", IsTaxExempt = true };
        var brand = new Brand { Name = "BrandX", Description = "BrandX" };
        _dbContext.Users.Add(customer);
        _dbContext.Categories.AddRange(taxableCategory, exemptCategory);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var taxableProduct = new Product
        {
            Id = 71L,
            Name = "Blender",
            Description = "Taxable item",
            StorageLocationNote = "",
            CategoryId = taxableCategory.Id,
            BrandId = brand.Id,
            IsTaxExempt = false,
            IsActive = true
        };
        var productExempt = new Product
        {
            Id = 72L,
            Name = "Medicine Pack",
            Description = "Product-level tax exempt",
            StorageLocationNote = "",
            CategoryId = taxableCategory.Id,
            BrandId = brand.Id,
            IsTaxExempt = true,
            IsActive = true
        };
        var categoryExemptProduct = new Product
        {
            Id = 73L,
            Name = "Bread",
            Description = "Category-level tax exempt",
            StorageLocationNote = "",
            CategoryId = exemptCategory.Id,
            BrandId = brand.Id,
            IsTaxExempt = false,
            IsActive = true
        };
        _dbContext.Products.AddRange(taxableProduct, productExempt, categoryExemptProduct);
        _dbContext.ProductUnitPrices.AddRange(
            new ProductUnitPrice { ProductId = taxableProduct.Id, Price = 600_000m, Currency = "IRR" },
            new ProductUnitPrice { ProductId = productExempt.Id, Price = 200_000m, Currency = "IRR" },
            new ProductUnitPrice { ProductId = categoryExemptProduct.Id, Price = 200_000m, Currency = "IRR" }
        );
        _dbContext.ProductStocks.AddRange(
            new ProductStock { ProductId = taxableProduct.Id, Quantity = 10, RowVersion = new byte[] { 0, 0, 0, 1 }, CreatedTime = DateTime.UtcNow },
            new ProductStock { ProductId = productExempt.Id, Quantity = 10, RowVersion = new byte[] { 0, 0, 0, 2 }, CreatedTime = DateTime.UtcNow },
            new ProductStock { ProductId = categoryExemptProduct.Id, Quantity = 10, RowVersion = new byte[] { 0, 0, 0, 3 }, CreatedTime = DateTime.UtcNow }
        );
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        // Gross subtotal = 600k (taxable) + 200k (product exempt) + 200k (category exempt) = 1,000,000
        // Discount = 100,000 -> NetSubtotal = 900,000
        // Taxable ratio = 600k / 1,000k = 0.6 -> Taxable net = 600,000 - 60,000 = 540,000
        // TaxRate = 0.10 -> TaxAmount = 54,000
        // ShippingAmount = 46,000
        // FinalAmount = 900,000 + 54,000 + 46,000 = 1,000,000
        var orderDto = await _orderService.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = customer.Id,
            Customer = customer.FirstName,
            BranchId = "default-branch",
            DiscountAmount = 100_000m,
            TaxRate = 0.10m,
            ShippingAmount = 46_000m,
            FinalTotal = 0m, // let server compute FinalAmount
            ShippingAddress = new ShippingAddressDto { AddressLine1 = "3 St", Street = "3 St", City = "Tehran", State = "Tehran", PostalCode = "12345", Country = "Iran" },
            Items = new List<CreateOrderItemRequest>
            {
                new() { ProductId = taxableProduct.Id, Quantity = 1, UnitPrice = 600_000m, TotalPrice = 600_000m },
                new() { ProductId = productExempt.Id, Quantity = 1, UnitPrice = 200_000m, TotalPrice = 200_000m },
                new() { ProductId = categoryExemptProduct.Id, Quantity = 1, UnitPrice = 200_000m, TotalPrice = 200_000m }
            },
            Payments = new List<OrderPaymentSplitDto>
            {
                new() { Amount = 400_000m, Method = "cash", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" },
                new() { Amount = 600_000m, Method = "credit", Status = PaymentStatus.Completed, BranchId = "default-branch" }
            }
        });

        Assert.Equal(0.10m, orderDto.TaxRate);
        Assert.Equal(54_000m, orderDto.TaxAmount);
        Assert.Equal(46_000m, orderDto.ShippingAmount);

        var persistedOrder = await _dbContext.Orders.Include(o => o.Items).SingleAsync(o => o.Id == orderDto.Id);
        Assert.Equal(900_000m, persistedOrder.NetSubtotal);
        Assert.Equal(1_000_000m, persistedOrder.FinalAmount);

        var allLines = await _dbContext.JournalEntryLines
            .Include(l => l.LedgerAccount)
            .Include(l => l.JournalEntry)
            .Where(l => !l.IsDeleted
                        && l.JournalEntry!.SourceDocumentType == FinanceSourceDocumentType.SalesOrder
                        && l.JournalEntry.SourceDocumentId == orderDto.Id)
            .ToListAsync();

        var totalDebit = allLines.Sum(l => l.DebitAmount);
        var totalCredit = allLines.Sum(l => l.CreditAmount);
        Assert.Equal(totalDebit, totalCredit);
        Assert.Equal(1_000_000m, totalDebit);

        Assert.Equal(400_000m, allLines.Where(l => l.LedgerAccount!.Code == "1100").Sum(l => l.DebitAmount));
        Assert.Equal(600_000m, allLines.Where(l => l.LedgerAccount!.Code == "1200").Sum(l => l.DebitAmount));
        Assert.Equal(900_000m, allLines.Where(l => l.LedgerAccount!.Code == "4000").Sum(l => l.CreditAmount));
        Assert.Equal(46_000m, allLines.Where(l => l.LedgerAccount!.Code == "4200").Sum(l => l.CreditAmount));
        Assert.Equal(54_000m, allLines.Where(l => l.LedgerAccount!.Code == "2200").Sum(l => l.CreditAmount));

        var bs = await _financeService.GetBalanceSheetAsync(branchId: "default-branch");
        Assert.True(bs.IsBalanced);
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
