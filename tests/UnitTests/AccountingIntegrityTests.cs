using System.Security.Claims;
using Application.Configuration;
using Application.DTOs;
using Application.Interfaces;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
using MapsterMapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;

namespace UnitTests;

public class AccountingIntegrityTests
{
    private static (AppDbContext Db, UnitOfWork Uow, FinanceService Finance, OrderService Orders) CreateInMemoryFixture(string? currentUserId = "acct-user-1")
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var db = new AppDbContext(options);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
        var userSvc = new Mock<ICurrentUserService>();
        userSvc.Setup(x => x.UserId).Returns(currentUserId ?? string.Empty);
        userSvc.Setup(x => x.Claims).Returns(Array.Empty<Claim>());

        var finance = new FinanceService(uow, userSvc.Object);
        var mapper = new Mock<IMapper>();
        mapper.Setup(m => m.Map<ShippingAddress>(It.IsAny<ShippingAddressDto>()))
            .Returns((ShippingAddressDto dto) => new ShippingAddress
            {
                AddressLine1 = dto.AddressLine1 ?? "",
                Street = dto.Street ?? "",
                City = dto.City ?? "",
                State = dto.State ?? "",
                PostalCode = dto.PostalCode ?? "",
                Country = dto.Country ?? ""
            });
        mapper.Setup(m => m.Map<OrderDto>(It.IsAny<Order>()))
            .Returns((Order o) => new OrderDto { Id = o.Id, CustomerId = o.CustomerId, Status = o.Status.ToString(), FinalTotal = o.FinalAmount, DiscountAmount = o.DiscountAmount });

        var orders = new OrderService(uow, new Mock<IBasketService>().Object, mapper.Object, new Mock<IRedisCacheService>().Object, finance);
        return (db, uow, finance, orders);
    }

    private static async Task<Order> SeedBasicCustomerProductAndOrderAsync(
        AppDbContext db,
        decimal unitPrice = 500_000m,
        decimal qty = 2m,
        decimal costPrice = 300_000m,
        int stockQty = 10,
        int soldQty = 2,
        string currency = "IRR")
    {
        var customer = new User
        {
            Id = "cust-" + Guid.NewGuid().ToString("N")[..8],
            FirstName = "Ali",
            LastName = "Rezaei",
            Username = "u-" + Guid.NewGuid().ToString("N")[..8],
            Email = "ali@example.com",
            PhoneNumber = "09120000001",
            PasswordHash = "",
            IsActive = true
        };
        var category = new Category
        {
            Id = 1,
            Name = "Coffee",
            Description = "Coffee Category"
        };
        var brand = new Brand
        {
            Id = 1,
            Name = "RoastCo",
            Description = "RoastCo Brand"
        };
        var product = new Product
        {
            Id = 10L,
            Name = "Coffee Beans",
            Description = "Arabica",
            StorageLocationNote = "",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true
        };
        var space = new StorageSpace { Id = 1, Name = "Main Space", Code = "S1", Address = "A", Description = "D", Used = 100, Capacity = 1000 };
        var shelf = new Shelf { Id = 1, SpaceId = 1, Name = "Shelf 1", Code = "SH1", Used = 100, Capacity = 1000 };
        var batch = new ProductInventoryBatch
        {
            Id = 1L,
            ProductId = product.Id,
            BatchNumber = "BATCH-01",
            CostPrice = costPrice,
            SellingPrice = unitPrice,
            Currency = currency,
            PricingTier = "retail",
            EffectiveDate = DateTime.UtcNow.AddDays(-5),
            Quantity = stockQty + soldQty,
            SoldQuantity = soldQty,
            Notes = ""
        };
        var stock = new ProductStock
        {
            Id = 1L,
            ProductId = product.Id,
            Quantity = stockQty,
            ReservedQuantity = 0,
            SpaceId = space.Id,
            ShelfId = shelf.Id,
            ProductInventoryBatchId = batch.Id,
            RowVersion = new byte[] { 1 }
        };
        var order = new Order
        {
            Id = "ord-" + Guid.NewGuid().ToString("N")[..8],
            CustomerId = customer.Id,
            Status = OrderStatus.Processing,
            Notes = "",
            RowVersion = new byte[] { 1 },
            ShippingAddress = new ShippingAddress { AddressLine1 = "1", Street = "1", City = "Tehran", State = "Tehran", PostalCode = "1", Country = "Iran" },
            Items = new List<OrderItem>
            {
                new()
                {
                    ProductId = product.Id,
                    Quantity = qty,
                    UnitPrice = unitPrice,
                    SpaceId = space.Id,
                    ShelfId = shelf.Id,
                    BatchCode = batch.BatchNumber
                }
            }
        };

        db.Users.Add(customer);
        db.Categories.Add(category);
        db.Brands.Add(brand);
        db.Products.Add(product);
        db.StorageSpaces.Add(space);
        db.Shelves.Add(shelf);
        db.InventoryBatch.Add(batch);
        db.ProductStocks.Add(stock);
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return order;
    }

    [Fact]
    public async Task SplitPayment_PostsExactSplitAmounts_AndBlocksOverpayment()
    {
        var (db, _, finance, _) = CreateInMemoryFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();
        var order = await SeedBasicCustomerProductAndOrderAsync(db, unitPrice: 500_000m, qty: 2m); // FinalAmount = 1,000,000

        var posted = await finance.RecordOrderPaymentsAsync(new[]
        {
            new RecordOrderFinanceDto { OrderId = order.Id, Amount = 250_000m, PaymentId = "p1", IdempotencyKey = "k1", FinanceAccountId = "default-cash", BranchId = "default-branch", PaymentMethod = FinancePaymentMethod.Cash },
            new RecordOrderFinanceDto { OrderId = order.Id, Amount = 350_000m, PaymentId = "p2", IdempotencyKey = "k2", FinanceAccountId = "default-cash", BranchId = "default-branch", PaymentMethod = FinancePaymentMethod.Card },
            new RecordOrderFinanceDto { OrderId = order.Id, Amount = 400_000m, PaymentId = "p3", IdempotencyKey = "k3", FinanceAccountId = "default-cash", BranchId = "default-branch", PaymentMethod = FinancePaymentMethod.BankTransfer }
        });

        Assert.Equal(3, posted.Count);
        Assert.Equal(new[] { 250_000m, 350_000m, 400_000m }, posted.Select(p => p.Amount).ToArray());

        var cashAccount = (await finance.GetAccountsAsync()).First(a => a.Id == "default-cash");
        Assert.Equal(1_000_000m, cashAccount.CurrentBalance);

        var trial = await finance.GetTrialBalanceAsync();
        Assert.Equal(1_000_000m, trial.First(t => t.AccountCode == "1100").ClosingDebit);
        Assert.Equal(1_000_000m, trial.First(t => t.AccountCode == "4000").ClosingCredit);

        // Retry with same idempotency key returns original without duplicating
        var retried = await finance.RecordOrderPaymentAsync(new RecordOrderFinanceDto
        {
            OrderId = order.Id,
            Amount = 250_000m,
            PaymentId = "p1",
            IdempotencyKey = "k1",
            FinanceAccountId = "default-cash",
            BranchId = "default-branch"
        });
        Assert.Equal(posted[0].Id, retried.Id);
        Assert.Equal(3, (await finance.GetTransactionsAsync()).Count);

        // Additional payment exceeding order.FinalAmount must throw
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.RecordOrderPaymentAsync(new RecordOrderFinanceDto
        {
            OrderId = order.Id,
            Amount = 1m,
            PaymentId = "p4",
            IdempotencyKey = "k4",
            FinanceAccountId = "default-cash",
            BranchId = "default-branch"
        }));
    }

    [Fact]
    public async Task Refund_PostsCreditToContraRevenue4100_RestoresStockAndReversesCogs()
    {
        var (db, _, finance, orders) = CreateInMemoryFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();

        var customer = new User { Id = "c1", FirstName = "Sara", LastName = "A", Username = "sara", Email = "s@e.com", PhoneNumber = "09121111111", PasswordHash = "", IsActive = true };
        var product = new Product { Id = 1L, Name = "Tea", Description = "Green", StorageLocationNote = "", IsActive = true };
        var space = new StorageSpace { Id = 1, Name = "S", Code = "S1", Address = "A", Description = "D", Used = 10, Capacity = 100 };
        var shelf = new Shelf { Id = 1, SpaceId = 1, Name = "SH", Code = "SH1", Used = 10, Capacity = 100 };
        var batch = new ProductInventoryBatch { Id = 1L, ProductId = 1L, BatchNumber = "B1", CostPrice = 60_000m, SellingPrice = 100_000m, Currency = "IRR", PricingTier = "retail", EffectiveDate = DateTime.UtcNow, Quantity = 5, SoldQuantity = 0, Notes = "" };
        var stock = new ProductStock { Id = 1L, ProductId = 1L, Quantity = 5, SpaceId = 1, ShelfId = 1, ProductInventoryBatchId = 1L, RowVersion = new byte[] { 1 } };
        db.Users.Add(customer);
        db.Products.Add(product);
        db.StorageSpaces.Add(space);
        db.Shelves.Add(shelf);
        db.InventoryBatch.Add(batch);
        db.ProductStocks.Add(stock);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // Create order selling 5 units (depletes stock to 0, SoldQuantity = 5, COGS = 300,000, Revenue = 500,000)
        var created = await orders.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = customer.Id,
            Customer = customer.FirstName,
            FinalTotal = 500_000m,
            Items = new List<CreateOrderItemRequest> { new() { ProductId = 1L, Quantity = 5, UnitPrice = 100_000m, TotalPrice = 500_000m, SpaceId = 1, ShelfId = 1, BatchCode = "B1" } },
            Payments = new List<OrderPaymentSplitDto> { new() { Amount = 500_000m, Method = "card", Status = PaymentStatus.Completed, FinanceAccountId = "default-cash", BranchId = "default-branch" } }
        });

        Assert.Equal(0, (await db.ProductStocks.AsNoTracking().FirstAsync(s => s.Id == 1L)).Quantity);
        Assert.Equal(5, (await db.InventoryBatch.AsNoTracking().FirstAsync(b => b.Id == 1L)).SoldQuantity);

        // Return 2 units with 200,000 refund
        await orders.CreateReturnAsync(new CreateReturnRequest
        {
            OrderId = created.Id,
            TotalRefund = 200_000m,
            Items = new List<ReturnItemDto> { new() { ProductId = 1L, Quantity = 2, UnitPrice = 100_000m, Reason = "damaged" } },
            Refunds = new List<OrderPaymentSplitDto> { new() { Id = "ref-1", Amount = 200_000m, Method = "card", FinanceAccountId = "default-cash", BranchId = "default-branch" } }
        });

        // Verify inventory & batch restored even though stock row was depleted to 0
        Assert.Equal(2, (await db.ProductStocks.AsNoTracking().FirstAsync(s => s.Id == 1L)).Quantity);
        Assert.Equal(3, (await db.InventoryBatch.AsNoTracking().FirstAsync(b => b.Id == 1L)).SoldQuantity);

        // Verify refund posted as Credit CustomerRefund debiting 4100 - Sales Returns & Allowances
        var txs = await finance.GetTransactionsAsync();
        var refundTx = Assert.Single(txs, t => t.SourceDocumentType == FinanceSourceDocumentType.CustomerRefund);
        Assert.Equal(FinanceTransactionDirection.Credit, refundTx.Direction);
        Assert.Equal(200_000m, refundTx.Amount);

        var cashAfter = (await finance.GetAccountsAsync()).First(a => a.Id == "default-cash");
        Assert.Equal(300_000m, cashAfter.CurrentBalance);

        var trial = await finance.GetTrialBalanceAsync();
        Assert.Equal(300_000m, trial.First(t => t.AccountCode == "1100").ClosingDebit);
        Assert.Equal(500_000m, trial.First(t => t.AccountCode == "4000").ClosingCredit);
        Assert.Equal(200_000m, trial.First(t => t.AccountCode == "4100").ClosingDebit);
        Assert.Equal(180_000m, trial.First(t => t.AccountCode == "5300").ClosingDebit); // 300k COGS - 120k reversed
        Assert.Equal(180_000m, trial.First(t => t.AccountCode == "1300").ClosingCredit);

        // Verify Overview reports net revenue = 500k - 200k = 300k, expense = 0
        var overview = await finance.GetOverviewAsync();
        Assert.Equal(300_000m, overview.TotalIncome);
        Assert.Equal(0m, overview.TotalExpense);
        Assert.Equal(300_000m, overview.NetProfit);
    }

    [Fact]
    public async Task CancelOrder_RestoresInventoryAndReversesCogs_AndPreventsDoubleCancel()
    {
        var (db, _, finance, orders) = CreateInMemoryFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();

        var customer = new User { Id = "c2", FirstName = "Mina", LastName = "B", Username = "mina", Email = "m@e.com", PhoneNumber = "09122222222", PasswordHash = "", IsActive = true };
        var product = new Product { Id = 2L, Name = "Sugar", Description = "White", StorageLocationNote = "", IsActive = true };
        var batch = new ProductInventoryBatch { Id = 2L, ProductId = 2L, BatchNumber = "B2", CostPrice = 40_000m, SellingPrice = 70_000m, Currency = "IRR", PricingTier = "retail", EffectiveDate = DateTime.UtcNow, Quantity = 4, SoldQuantity = 0, Notes = "" };
        var stock = new ProductStock { Id = 2L, ProductId = 2L, Quantity = 4, ProductInventoryBatchId = 2L, RowVersion = new byte[] { 1 } };
        db.Users.Add(customer);
        db.Products.Add(product);
        db.InventoryBatch.Add(batch);
        db.ProductStocks.Add(stock);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var created = await orders.CreateStorefrontOrderAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            Items = new List<CreateStorefrontOrderItemRequest> { new() { ProductId = 2L, Quantity = 4, Price = 70_000m } }
        });

        Assert.Equal(0, (await db.ProductStocks.AsNoTracking().FirstAsync(s => s.Id == 2L)).Quantity);
        Assert.Equal(4, (await db.InventoryBatch.AsNoTracking().FirstAsync(b => b.Id == 2L)).SoldQuantity);

        await orders.CancelOrderAsync(created.Id);

        Assert.Equal(4, (await db.ProductStocks.AsNoTracking().FirstAsync(s => s.Id == 2L)).Quantity);
        Assert.Equal(0, (await db.InventoryBatch.AsNoTracking().FirstAsync(b => b.Id == 2L)).SoldQuantity);

        var trial = await finance.GetTrialBalanceAsync();
        Assert.Equal(0m, trial.First(t => t.AccountCode == "1300").ClosingDebit);
        Assert.Equal(0m, trial.First(t => t.AccountCode == "1300").ClosingCredit);
        Assert.Equal(0m, trial.First(t => t.AccountCode == "5300").ClosingDebit);
        Assert.Equal(0m, trial.First(t => t.AccountCode == "5300").ClosingCredit);

        await Assert.ThrowsAsync<InvalidOperationException>(() => orders.CancelOrderAsync(created.Id));
    }

    [Fact]
    public async Task ReversalEngine_BalancesTrialBalanceAndRestoresAccountBalance()
    {
        var (db, _, finance, _) = CreateInMemoryFixture(currentUserId: "auditor-42");
        using var _ = db;
        await finance.EnsureDefaultsAsync();

        var tx = await finance.CreateTransactionAsync(new CreateFinancialTransactionDto
        {
            FinanceAccountId = "default-cash",
            BranchId = "default-branch",
            Type = "sale",
            Amount = 750_000m,
            AutoPost = true,
            Description = "Counter sale"
        });

        Assert.Equal(750_000m, (await finance.GetAccountsAsync()).First(a => a.Id == "default-cash").CurrentBalance);

        var reversedTx = await finance.ReverseTransactionAsync(tx.Id, "Duplicate entry", "auditor-42");
        Assert.NotNull(reversedTx);
        Assert.Equal(FinancialTransactionStatus.Reversed, reversedTx!.Status);
        Assert.Equal(0m, (await finance.GetAccountsAsync()).First(a => a.Id == "default-cash").CurrentBalance);

        var journals = await finance.GetJournalEntriesAsync(new JournalEntryQueryParams { PageIndex = 1, PageSize = 10 });
        Assert.Equal(2, journals.TotalCount);
        Assert.Contains(journals.Items, j => j.Status == "reversed");
        Assert.Contains(journals.Items, j => j.Status == "posted" && j.ReversalOfJournalEntryId == tx.JournalEntryId && j.CreatedBy == "auditor-42");

        var trial = await finance.GetTrialBalanceAsync();
        Assert.Equal(0m, trial.First(t => t.AccountCode == "1100").ClosingDebit);
        Assert.Equal(0m, trial.First(t => t.AccountCode == "1100").ClosingCredit);
        Assert.Equal(0m, trial.First(t => t.AccountCode == "4000").ClosingCredit);

        // Overview excludes reversed transaction
        Assert.Equal(0m, (await finance.GetOverviewAsync()).TotalIncome);

        // Double reversal blocked
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.ReverseTransactionAsync(tx.Id, "Retry", "auditor-42"));
    }

    [Fact]
    public async Task AccountingPeriodLocks_BlockPostingOnAllEntryPoints_AndPreventReopeningLocked()
    {
        var (db, _, finance, _) = CreateInMemoryFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();

        var coa = await finance.GetChartOfAccountsAsync();
        var cashLedger = coa.First(a => a.Code == "1100");
        var revLedger = coa.First(a => a.Code == "4000");
        var bill = await finance.CreateBillAsync(new CreateRecurringBillDto { Name = "Internet", Amount = 100_000m, AccountId = "default-cash" });
        await finance.CreatePayrollEntryAsync(new CreatePayrollEntryDto { EmployeeName = "Emp A", BaseSalary = 500_000m, Period = "2026-12", BranchId = "default-branch" });

        var today = DateTime.UtcNow.Date;
        var period = await finance.OpenAccountingPeriodAsync(new CreateAccountingPeriodDto
        {
            Name = "Current Period",
            StartsOn = today.AddDays(-1),
            EndsOn = today.AddDays(1)
        });
        Assert.Equal(AccountingPeriodStatus.Open, period.Status);

        // Close period
        var closed = await finance.CloseAccountingPeriodAsync(period.Id, "controller-1");
        Assert.Equal(AccountingPeriodStatus.Closed, closed!.Status);
        Assert.True(closed.IsClosed);

        // All posting methods must be blocked
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Date = today.ToString("o"),
            Description = "Blocked JE",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = cashLedger.Id, Debit = 10_000m },
                new() { AccountId = revLedger.Id, Credit = 10_000m }
            }
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.CreateTransactionAsync(new CreateFinancialTransactionDto
        {
            FinanceAccountId = "default-cash",
            BranchId = "default-branch",
            Amount = 10_000m,
            TransactionDate = today,
            AutoPost = true
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.PayBillAsync(bill.Id, new PayBillDto { AccountId = "default-cash", PaymentDate = today.ToString("o") }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.RunPayrollCycleAsync(new RunPayrollCycleDto { Period = "2026-12", BranchId = "default-branch", AccountId = "default-cash" }));

        // Reopen Closed works
        var reopened = await finance.ReopenAccountingPeriodAsync(period.Id);
        Assert.Equal(AccountingPeriodStatus.Open, reopened!.Status);

        // Lock is permanent
        var locked = await finance.LockAccountingPeriodAsync(period.Id, "cfo-1");
        Assert.Equal(AccountingPeriodStatus.Locked, locked!.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.ReopenAccountingPeriodAsync(period.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.CloseAccountingPeriodAsync(period.Id, "cfo-1"));
    }

    [Fact]
    public async Task CreateJournalEntry_EnforcesBranchMatch_BothSidesRejection_PostingAllowed_AndCurrentUser()
    {
        var (db, _, finance, _) = CreateInMemoryFixture(currentUserId: "chief-accountant");
        using var _ = db;
        await finance.EnsureDefaultsAsync();

        var branch2 = await finance.CreateBranchAsync(new CreateFinanceBranchDto { Name = "Branch Two", Code = "BR2" });
        var branch2Cash = await finance.CreateAccountAsync(new CreateFinanceAccountDto { Name = "Branch 2 Cash", Type = "cash", BranchId = branch2.Id, Currency = "IRR", Balance = 0m });

        var nonPosting = new ChartOfAccount
        {
            Id = "group-1000",
            TenantId = FinanceDefaults.TenantId,
            Code = "1000",
            Name = "Assets Header",
            Type = LedgerAccountType.Asset,
            NormalBalance = LedgerAccountNormalBalance.Debit,
            IsPostingAllowed = false,
            IsActive = true
        };
        db.ChartOfAccounts.Add(nonPosting);
        await db.SaveChangesAsync();

        var coa = await finance.GetChartOfAccountsAsync();
        var cashLedger = coa.First(a => a.Code == "1100");
        var revLedger = coa.First(a => a.Code == "4000");

        // 1. Reject line with both Debit > 0 and Credit > 0
        await Assert.ThrowsAsync<ArgumentException>(() => finance.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = cashLedger.Id, Debit = 100m, Credit = 50m },
                new() { AccountId = revLedger.Id, Debit = 0m, Credit = 50m }
            }
        }));

        // 2. Reject IsPostingAllowed == false
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = nonPosting.Id, Debit = 100m },
                new() { AccountId = revLedger.Id, Credit = 100m }
            }
        }));

        // 3. Reject missing BranchId when linked to FinanceAccount
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = cashLedger.Id, Debit = 100m },
                new() { AccountId = revLedger.Id, Credit = 100m }
            }
        }));

        // 4. Posting to Branch 2 updates ONLY Branch 2's FinanceAccount and stamps PostedBy
        var je = await finance.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = branch2.Id,
            Description = "Branch 2 sale",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = cashLedger.Id, Debit = 250_000m },
                new() { AccountId = revLedger.Id, Credit = 250_000m }
            }
        });

        Assert.Equal("chief-accountant", je.CreatedBy);
        var accounts = await finance.GetAccountsAsync();
        Assert.Equal(0m, accounts.First(a => a.Id == "default-cash").CurrentBalance);
        Assert.Equal(250_000m, accounts.First(a => a.Id == branch2Cash.Id).CurrentBalance);
    }

    [Fact]
    public async Task CurrencyStandardization_ConvertsIrtToCanonicalIrr_Without10xMismatch()
    {
        var (db, _, finance, _) = CreateInMemoryFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();

        Assert.Equal(1235m, FinanceMoney.Normalize(1234.6m, FinanceCurrency.IRT));
        Assert.Equal(500_000m, FinanceMoney.ToRial(50_000m));
        Assert.Equal(50_000m, FinanceMoney.ToToman(500_000m));
        Assert.Throws<InvalidOperationException>(() => FinanceMoney.ToRial(10m, FinanceCurrency.USD));

        var order = await SeedBasicCustomerProductAndOrderAsync(db, unitPrice: 500_000m, qty: 1m); // 500,000 IRR = 50,000 IRT
        var tx = await finance.RecordOrderPaymentAsync(new RecordOrderFinanceDto
        {
            OrderId = order.Id,
            Amount = 50_000m,
            Currency = FinanceCurrency.IRT,
            PaymentId = "pay-irt-1",
            IdempotencyKey = "idem-irt-1",
            FinanceAccountId = "default-cash",
            BranchId = "default-branch"
        });

        Assert.Equal(FinanceCurrency.IRR, tx.Currency);
        Assert.Equal(500_000m, tx.Amount);
        Assert.Equal(500_000m, (await finance.GetAccountsAsync()).First(a => a.Id == "default-cash").CurrentBalance);

        // Posting IRR to an IRT FinanceAccount updates the IRT account in Toman while keeping ledger in canonical IRR
        var tomanAccount = await finance.CreateAccountAsync(new CreateFinanceAccountDto
        {
            Name = "Toman Till",
            Type = "cash",
            BranchId = "default-branch",
            Currency = "IRT",
            Balance = 0m
        });
        await finance.CreateTransactionAsync(new CreateFinancialTransactionDto
        {
            FinanceAccountId = tomanAccount.Id,
            BranchId = "default-branch",
            Type = "sale",
            Amount = 200_000m,
            Currency = FinanceCurrency.IRR,
            AutoPost = true
        });
        Assert.Equal(20_000m, (await finance.GetAccountsAsync()).First(a => a.Id == tomanAccount.Id).CurrentBalance);
        Assert.Equal(700_000m, (await finance.GetOverviewAsync()).CashOnHand); // 500k IRR + 20k IRT (=200k IRR)
    }

    [Fact]
    public async Task SqliteConcurrencyAndAtomicity_SequencesUnique_BalancesExact_AndRollbackWorks()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"acct-concurrency-{Guid.NewGuid():N}.db");
        try
        {
            var connStr = $"Data Source={dbFile};Default Timeout=30";
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connStr)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .Options;

            var mockCache = new Mock<IDistributedCache>();
            string orderId;

            using (var setupDb = new SqliteTestDbContext(options))
            {
                setupDb.Database.EnsureCreated();
                await setupDb.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                // Simulate SQL Server automatic rowversion bump on every FinanceAccounts update.
                await setupDb.Database.ExecuteSqlRawAsync(
                    """
                    CREATE TRIGGER TR_FinanceAccounts_BumpRowVersion
                    AFTER UPDATE ON FinanceAccounts
                    BEGIN
                        UPDATE FinanceAccounts SET RowVersion = randomblob(8) WHERE Id = NEW.Id;
                    END;
                    """);

                var finance = new FinanceService(new UnitOfWork(setupDb, mockCache.Object));
                await finance.EnsureDefaultsAsync();

                var order = await SeedBasicCustomerProductAndOrderAsync(setupDb, unitPrice: 100_000m, qty: 12m, costPrice: 0m, stockQty: 20, soldQty: 0);
                orderId = order.Id;

                // Seed promotion with MaxUsage = 1 for atomicity rollback test
                setupDb.Promotions.Add(new Promotion
                {
                    Id = 1,
                    Code = "ONCE",
                    Name = "ONCE",
                    Description = "One-time promo",
                    StartDate = DateTime.UtcNow.AddDays(-1),
                    EndDate = DateTime.UtcNow.AddDays(1),
                    IsEnabled = true,
                    Scope = PromotionScope.Order,
                    Discounts = new List<Discount> { new() { Id = 1, Type = DiscountType.FixedAmount, Value = 10_000m, MaxUsage = 1, UsedCount = 0 } }
                });
                await setupDb.SaveChangesAsync();
            }

            // 1. Atomic rollback: order with valid promo code + insufficient stock must roll back promo UsedCount, order, and customer.
            using (var rollbackDb = new SqliteTestDbContext(options))
            {
                var uow = new UnitOfWork(rollbackDb, mockCache.Object);
                var finance = new FinanceService(uow);
                var orders = new OrderService(uow, new Mock<IBasketService>().Object, new Mock<IMapper>().Object, new Mock<IRedisCacheService>().Object, finance);

                await Assert.ThrowsAsync<InvalidOperationException>(() => orders.CreateManualOrderAsync(new CreateManualOrderRequest
                {
                    Customer = "Rollback User",
                    CustomerPhone = "09129999999",
                    PromotionCode = "ONCE",
                    Items = new List<CreateOrderItemRequest> { new() { ProductId = 10L, Quantity = 999, UnitPrice = 100_000m, TotalPrice = 99_900_000m } },
                    Payments = new List<OrderPaymentSplitDto>()
                }));
            }

            using (var verifyRollbackDb = new SqliteTestDbContext(options))
            {
                Assert.Equal(0, await verifyRollbackDb.Discount.Select(d => d.UsedCount).FirstAsync());
                Assert.False(await verifyRollbackDb.Users.AnyAsync(u => u.PhoneNumber == "09129999999"));
                Assert.Equal(1, await verifyRollbackDb.Orders.CountAsync());
            }

            // 2. Concurrent split-payment checkouts against the exact same SQLite DB & FinanceAccount
            const int concurrentCount = 12;
            var tasks = Enumerable.Range(1, concurrentCount).Select(i => Task.Run(async () =>
            {
                using var db = new SqliteTestDbContext(options);
                var finance = new FinanceService(new UnitOfWork(db, mockCache.Object));
                return await finance.RecordOrderPaymentAsync(new RecordOrderFinanceDto
                {
                    OrderId = orderId,
                    Amount = 100_000m,
                    Currency = FinanceCurrency.IRR,
                    PaymentId = $"conc-pay-{i}",
                    IdempotencyKey = $"conc-idem-{i}",
                    FinanceAccountId = "default-cash",
                    BranchId = "default-branch",
                    PaymentMethod = FinancePaymentMethod.OnlineGateway
                });
            })).ToArray();

            var results = await Task.WhenAll(tasks);

            Assert.Equal(concurrentCount, results.Length);
            Assert.Equal(concurrentCount, results.Select(r => r.Code).Distinct().Count());
            Assert.Equal(concurrentCount, results.Select(r => r.JournalEntryId).Distinct().Count());

            using (var verifyDb = new SqliteTestDbContext(options))
            {
                var cash = await verifyDb.FinanceAccounts.FirstAsync(a => a.Id == "default-cash");
                Assert.Equal(1_200_000m, cash.CurrentBalance);

                var journalNumbers = await verifyDb.JournalEntries.Select(j => j.JournalNumber).ToListAsync();
                Assert.Equal(concurrentCount, journalNumbers.Distinct().Count());

                // Verify DB unique index directly rejects duplicate IdempotencyKey
                verifyDb.FinancialTransactions.Add(new FinancialTransaction
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = FinanceDefaults.TenantId,
                    Code = "FT-MANUAL-DUP-CHECK",
                    SourceDocumentType = FinanceSourceDocumentType.SalesOrder,
                    SourceDocumentId = orderId,
                    PaymentId = "other-pay",
                    IdempotencyKey = "conc-idem-1",
                    Direction = FinanceTransactionDirection.Debit,
                    Amount = 100m,
                    Currency = FinanceCurrency.IRR,
                    PaymentMethod = FinancePaymentMethod.Cash,
                    FinanceAccountId = "default-cash",
                    TransactionDate = DateTime.UtcNow
                });
                await Assert.ThrowsAsync<DbUpdateException>(() => verifyDb.SaveChangesAsync());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    private sealed class SqliteTestDbContext : AppDbContext
    {
        public SqliteTestDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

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
}
