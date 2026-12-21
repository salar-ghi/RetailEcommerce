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

public class MultiStorePosAndTransfersTests
{
    private static (AppDbContext Db, UnitOfWork Uow, FinanceService Finance, OrderService Orders) CreateInMemoryFixture(string userId = "cashier-1")
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new AppDbContext(options);
        var uow = new UnitOfWork(db, new Mock<IDistributedCache>().Object);
        var userSvc = new Mock<ICurrentUserService>();
        userSvc.Setup(x => x.UserId).Returns(userId);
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
            .Returns((Order o) => new OrderDto
            {
                Id = o.Id,
                CustomerId = o.CustomerId,
                Status = o.Status.ToString(),
                Channel = o.Channel switch
                {
                    OrderChannel.PhysicalPos => "physical_pos",
                    OrderChannel.Phone => "phone",
                    OrderChannel.Marketplace => "marketplace",
                    _ => "online"
                },
                BranchId = o.BranchId,
                RegisterId = o.RegisterId,
                CashierShiftId = o.CashierShiftId,
                FinalTotal = o.FinalAmount
            });

        var orders = new OrderService(uow, new Mock<IBasketService>().Object, mapper.Object, new Mock<IRedisCacheService>().Object, finance);
        return (db, uow, finance, orders);
    }

    private static async Task SeedCatalogAsync(AppDbContext db, long productId = 1L, int quantity = 50)
    {
        db.Users.Add(new User
        {
            Id = "cust-pos",
            FirstName = "Reza",
            LastName = "Moradi",
            Username = "reza-pos",
            Email = "reza@example.com",
            PhoneNumber = "09123334455",
            PasswordHash = "",
            IsActive = true
        });
        db.Categories.Add(new Category { Id = 1, Name = "Grocery", Description = "Grocery" });
        db.Brands.Add(new Brand { Id = 1, Name = "BrandX", Description = "BrandX" });
        db.Products.Add(new Product { Id = productId, Name = "Milk", Description = "Fresh", CategoryId = 1, BrandId = 1, StorageLocationNote = "", IsActive = true });
        db.ProductUnitPrices.Add(new ProductUnitPrice { ProductId = productId, Price = 100_000m, Currency = "IRR" });
        db.ProductStocks.Add(new ProductStock { Id = productId, ProductId = productId, Quantity = quantity, RowVersion = new byte[] { 1 } });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task OnlineStorefrontOrder_ResolvesOnlineBranchAndGatewayAutomatically()
    {
        var (db, _, finance, orders) = CreateInMemoryFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();
        await SeedCatalogAsync(db);

        var defaults = await finance.ResolveOnlineStoreDefaultsAsync();
        Assert.Equal("online-store-branch", defaults.BranchId);
        Assert.Equal("online-gateway", defaults.FinanceAccountId);

        var created = await orders.CreateStorefrontOrderAsync(new CreateStorefrontOrderRequest
        {
            UserId = "cust-pos",
            Items = new List<CreateStorefrontOrderItemRequest> { new() { ProductId = 1L, Quantity = 2, Price = 100_000m } }
        });

        var storedOrder = await db.Orders.Include(o => o.Payments).FirstAsync(o => o.Id == created.Id);
        Assert.Equal(OrderChannel.Online, storedOrder.Channel);
        Assert.Equal(defaults.BranchId, storedOrder.BranchId);
        Assert.Null(storedOrder.RegisterId);
        Assert.Null(storedOrder.CashierShiftId);
        Assert.Equal(defaults.BranchId, storedOrder.Payments[0].BranchId);
        Assert.Equal(defaults.FinanceAccountId, storedOrder.Payments[0].FinanceAccountId);
    }

    [Fact]
    public async Task PhysicalPosOrder_RequiresActiveBranchAndRegister_AndRejectsInvalidCombinations()
    {
        var (db, _, finance, orders) = CreateInMemoryFixture();
        using var _ = db;
        await finance.EnsureDefaultsAsync();
        await SeedCatalogAsync(db);

        var branch1 = await finance.CreateBranchAsync(new CreateFinanceBranchDto { Name = "Branch 1", Code = "BR1", Type = "supermarket" });
        var branch2 = await finance.CreateBranchAsync(new CreateFinanceBranchDto { Name = "Branch 2", Code = "BR2", Type = "chain_store" });
        var br1Cash = await finance.CreateAccountAsync(new CreateFinanceAccountDto { Name = "BR1 Cash", Type = "cash", BranchId = branch1.Id, Currency = "IRR" });
        var reg1 = await finance.CreateRegisterAsync(new CreateCashRegisterDto { BranchId = branch1.Id, Name = "POS 1", Code = "POS-1", FinanceAccountId = br1Cash.Id });

        // Missing BranchId
        await Assert.ThrowsAsync<InvalidOperationException>(() => orders.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = "cust-pos",
            Customer = "Reza",
            Channel = "physical_pos",
            RegisterId = reg1.Id,
            Items = new List<CreateOrderItemRequest> { new() { ProductId = 1L, Quantity = 1, UnitPrice = 50_000m, TotalPrice = 50_000m } },
            Payments = new List<OrderPaymentSplitDto>()
        }));

        // Missing RegisterId
        await Assert.ThrowsAsync<InvalidOperationException>(() => orders.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = "cust-pos",
            Customer = "Reza",
            Channel = "physical_pos",
            BranchId = branch1.Id,
            Items = new List<CreateOrderItemRequest> { new() { ProductId = 1L, Quantity = 1, UnitPrice = 50_000m, TotalPrice = 50_000m } },
            Payments = new List<OrderPaymentSplitDto>()
        }));

        // Mismatched BranchId & RegisterId
        await Assert.ThrowsAsync<InvalidOperationException>(() => orders.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = "cust-pos",
            Customer = "Reza",
            Channel = "physical_pos",
            BranchId = branch2.Id,
            RegisterId = reg1.Id,
            Items = new List<CreateOrderItemRequest> { new() { ProductId = 1L, Quantity = 1, UnitPrice = 50_000m, TotalPrice = 50_000m } },
            Payments = new List<OrderPaymentSplitDto>()
        }));

        // Inactive register rejected
        await finance.UpdateRegisterAsync(reg1.Id, new UpdateCashRegisterDto { IsActive = false });
        await Assert.ThrowsAsync<InvalidOperationException>(() => orders.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = "cust-pos",
            Customer = "Reza",
            Channel = "physical_pos",
            BranchId = branch1.Id,
            RegisterId = reg1.Id,
            Items = new List<CreateOrderItemRequest> { new() { ProductId = 1L, Quantity = 1, UnitPrice = 50_000m, TotalPrice = 50_000m } },
            Payments = new List<OrderPaymentSplitDto>()
        }));
    }

    [Fact]
    public async Task CashierShift_XReport_CashDropToSafe_AndZReportVarianceJournalWorkAccurately()
    {
        var (db, _, finance, orders) = CreateInMemoryFixture(userId: "cashier-42");
        using var _ = db;
        await finance.EnsureDefaultsAsync();
        await SeedCatalogAsync(db);
        var priceRow = await db.ProductUnitPrices.AsTracking().FirstAsync(p => p.ProductId == 1L);
        priceRow.Price = 650_000m;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var branch = await finance.CreateBranchAsync(new CreateFinanceBranchDto { Name = "Vanak Store", Code = "VNK", Type = "supermarket" });
        var tillAccount = await finance.CreateAccountAsync(new CreateFinanceAccountDto { Name = "Vanak Till 1", Type = "cash", BranchId = branch.Id, Currency = "IRR", Balance = 500_000m });
        var safeAccount = await finance.CreateAccountAsync(new CreateFinanceAccountDto { Name = "Vanak Safe", Type = "bank", BranchId = branch.Id, Currency = "IRR", Balance = 0m });
        var register = await finance.CreateRegisterAsync(new CreateCashRegisterDto { BranchId = branch.Id, Name = "Register 1", Code = "VNK-REG-1", FinanceAccountId = tillAccount.Id });

        // Open shift with 500,000 float
        var shift = await finance.OpenShiftAsync(new OpenCashierShiftDto { RegisterId = register.Id, OpeningFloat = 500_000m });
        Assert.Equal(CashierShiftStatus.Open, shift.Status);
        Assert.Equal(500_000m, shift.ExpectedCash);

        // Second open shift on same register must fail
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.OpenShiftAsync(new OpenCashierShiftDto { RegisterId = register.Id, OpeningFloat = 100_000m }));

        // POS Order 1: 300,000 Cash + 200,000 Card + 100,000 Wallet + 50,000 Credit = 650,000 (auto-attaches open shift)
        var order1 = await orders.CreateManualOrderAsync(new CreateManualOrderRequest
        {
            CustomerId = "cust-pos",
            Customer = "Reza",
            Channel = "physical_pos",
            BranchId = branch.Id,
            RegisterId = register.Id,
            FinalTotal = 650_000m,
            Items = new List<CreateOrderItemRequest> { new() { ProductId = 1L, Quantity = 1, UnitPrice = 650_000m, TotalPrice = 650_000m } },
            Payments = new List<OrderPaymentSplitDto>
            {
                new() { Method = "cash", Amount = 300_000m, Status = PaymentStatus.Completed },
                new() { Method = "card", Amount = 200_000m, Status = PaymentStatus.Completed },
                new() { Method = "wallet", Amount = 100_000m, Status = PaymentStatus.Completed },
                new() { Method = "credit", Amount = 50_000m, Status = PaymentStatus.Pending }
            }
        });
        Assert.Equal(shift.Id, order1.CashierShiftId);
        Assert.Equal("physical_pos", order1.Channel);

        // Cash refund of 50,000 on order1
        await orders.CreateReturnAsync(new CreateReturnRequest
        {
            OrderId = order1.Id,
            TotalRefund = 50_000m,
            Refunds = new List<OrderPaymentSplitDto> { new() { Id = "pos-ref-1", Method = "cash", Amount = 50_000m, FinanceAccountId = tillAccount.Id, BranchId = branch.Id } }
        });

        // Cash in +100,000 (drawer float top-up) & cash drop -250,000 to safe
        var cashIn = await finance.RecordShiftCashMovementAsync(shift.Id, new CashShiftMovementRequestDto { Type = CashShiftMovementType.CashIn, Amount = 100_000m, Reason = "Extra small bills" });
        Assert.Equal(850_000m, cashIn.ExpectedCashAfter); // 500k + 300k - 50k + 100k

        var cashDrop = await finance.RecordShiftCashMovementAsync(shift.Id, new CashShiftMovementRequestDto { Type = CashShiftMovementType.CashDrop, Amount = 250_000m, DestinationAccountId = safeAccount.Id, Reason = "Midday safe drop" });
        Assert.Equal(600_000m, cashDrop.ExpectedCashAfter);
        Assert.NotNull(cashDrop.JournalEntryId);

        // Dropping more than expected cash must fail
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.RecordShiftCashMovementAsync(shift.Id, new CashShiftMovementRequestDto { Type = CashShiftMovementType.CashDrop, Amount = 700_000m }));

        // Verify X-Report live summary
        var xReport = await finance.GetShiftXReportAsync(shift.Id);
        Assert.NotNull(xReport);
        Assert.False(xReport!.IsZReport);
        Assert.Equal(1, xReport.OrderCount);
        Assert.Equal(300_000m, xReport.CashSales);
        Assert.Equal(200_000m, xReport.CardPosSales);
        Assert.Equal(100_000m, xReport.WalletSales);
        Assert.Equal(50_000m, xReport.CreditSales);
        Assert.Equal(650_000m, xReport.GrossSales);
        Assert.Equal(50_000m, xReport.CashRefunds);
        Assert.Equal(50_000m, xReport.TotalRefunds);
        Assert.Equal(600_000m, xReport.NetSales);
        Assert.Equal(100_000m, xReport.CashInTotal);
        Assert.Equal(250_000m, xReport.CashDropTotal);
        Assert.Equal(600_000m, xReport.ExpectedCash);

        // Capture till balance before closing with shortage
        var tillBeforeClose = (await finance.GetAccountsAsync()).First(a => a.Id == tillAccount.Id).CurrentBalance;
        var safeAfterDrop = (await finance.GetAccountsAsync()).First(a => a.Id == safeAccount.Id).CurrentBalance;
        Assert.Equal(250_000m, safeAfterDrop);

        // Close shift (Z-report) with 580,000 counted cash -> -20,000 shortage!
        var zReport = await finance.CloseShiftAsync(shift.Id, new CloseCashierShiftDto { CountedCash = 580_000m, ClosingNotes = "Short 20k" });
        Assert.True(zReport.IsZReport);
        Assert.Equal(CashierShiftStatus.Closed, zReport.Status);
        Assert.Equal(600_000m, zReport.ExpectedCash);
        Assert.Equal(580_000m, zReport.CountedCash);
        Assert.Equal(-20_000m, zReport.Variance);
        Assert.NotNull(zReport.VarianceJournalEntryId);

        var tillAfterClose = (await finance.GetAccountsAsync()).First(a => a.Id == tillAccount.Id).CurrentBalance;
        Assert.Equal(tillBeforeClose - 20_000m, tillAfterClose);

        // Verify Cash Over/Short 5900 debited by 20,000
        var trial = await finance.GetTrialBalanceAsync();
        Assert.Equal(20_000m, trial.First(t => t.AccountCode == "5900").ClosingDebit);

        // Reconcile shift
        var reconciled = await finance.ReconcileShiftAsync(shift.Id);
        Assert.Equal(CashierShiftStatus.Reconciled, reconciled!.Status);

        // Test overage variance on a second shift (DR 1100 / CR 5900)
        var shift2 = await finance.OpenShiftAsync(new OpenCashierShiftDto { RegisterId = register.Id, OpeningFloat = 100_000m });
        var zReport2 = await finance.CloseShiftAsync(shift2.Id, new CloseCashierShiftDto { CountedCash = 115_000m });
        Assert.Equal(15_000m, zReport2.Variance);
        Assert.Equal(tillAfterClose + 15_000m, (await finance.GetAccountsAsync()).First(a => a.Id == tillAccount.Id).CurrentBalance);
        var trial2 = await finance.GetTrialBalanceAsync();
        Assert.Equal(5_000m, trial2.First(t => t.AccountCode == "5900").ClosingDebit); // 20k short - 15k over = 5k net short
    }

    [Fact]
    public async Task InterBranchTransfer_UpdatesBothAccountsAtomically_AndExcludesFromConsolidatedPnL()
    {
        var (db, _, finance, _) = CreateInMemoryFixture(userId: "treasury-1");
        using var _ = db;
        await finance.EnsureDefaultsAsync();

        var hq = await finance.CreateBranchAsync(new CreateFinanceBranchDto { Name = "HQ", Code = "HQ", Type = "headoffice" });
        var store = await finance.CreateBranchAsync(new CreateFinanceBranchDto { Name = "Store A", Code = "STA", Type = "supermarket" });
        var storeCash = await finance.CreateAccountAsync(new CreateFinanceAccountDto { Name = "Store A Cash", Type = "cash", BranchId = store.Id, Currency = "IRR", Balance = 2_000_000m });
        var hqBank = await finance.CreateAccountAsync(new CreateFinanceAccountDto { Name = "HQ Bank", Type = "bank", BranchId = hq.Id, Currency = "IRR", Balance = 5_000_000m });

        var result = await finance.CreateInterBranchTransferAsync(new CreateInterBranchTransferDto
        {
            SourceAccountId = storeCash.Id,
            DestinationAccountId = hqBank.Id,
            Amount = 750_000m,
            Currency = FinanceCurrency.IRR,
            Description = "Daily cash sweep",
            IdempotencyKey = "sweep-2026-12-20"
        });

        Assert.StartsWith("TR-", result.TransferReference);
        Assert.Equal(1_250_000m, result.SourceNewBalance);
        Assert.Equal(5_750_000m, result.DestinationNewBalance);
        Assert.Equal(store.Id, result.SourceBranchId);
        Assert.Equal(hq.Id, result.DestinationBranchId);

        // Idempotent retry returns same transfer without double-moving money
        var retry = await finance.CreateInterBranchTransferAsync(new CreateInterBranchTransferDto
        {
            SourceAccountId = storeCash.Id,
            DestinationAccountId = hqBank.Id,
            Amount = 750_000m,
            IdempotencyKey = "sweep-2026-12-20"
        });
        Assert.Equal(result.TransferReference, retry.TransferReference);
        Assert.Equal(1_250_000m, (await finance.GetAccountsAsync()).First(a => a.Id == storeCash.Id).CurrentBalance);
        Assert.Equal(5_750_000m, (await finance.GetAccountsAsync()).First(a => a.Id == hqBank.Id).CurrentBalance);

        // Consolidated overview P&L must NOT treat internal transfer as income or expense
        var overview = await finance.GetOverviewAsync();
        Assert.Equal(0m, overview.TotalIncome);
        Assert.Equal(0m, overview.TotalExpense);
        Assert.Equal(7_000_000m, overview.CashOnHand);

        // Reject same source & destination
        await Assert.ThrowsAsync<InvalidOperationException>(() => finance.CreateInterBranchTransferAsync(new CreateInterBranchTransferDto
        {
            SourceAccountId = storeCash.Id,
            DestinationAccountId = storeCash.Id,
            Amount = 10_000m
        }));
    }

    [Fact]
    public async Task Sqlite_OpenShiftFilteredUniqueIndex_AndConcurrentTransfers_AreSafe()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"pos-concurrency-{Guid.NewGuid():N}.db");
        try
        {
            var connStr = $"Data Source={dbFile};Default Timeout=30";
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connStr)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .Options;
            var mockCache = new Mock<IDistributedCache>();
            string srcId, dstId, regId;

            using (var setupDb = new SqlitePosTestDbContext(options))
            {
                setupDb.Database.EnsureCreated();
                await setupDb.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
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
                var hq = await finance.CreateBranchAsync(new CreateFinanceBranchDto { Name = "HQ", Code = "HQ", Type = "headoffice" });
                var store = await finance.CreateBranchAsync(new CreateFinanceBranchDto { Name = "Store", Code = "ST1", Type = "supermarket" });
                var src = await finance.CreateAccountAsync(new CreateFinanceAccountDto { Name = "Till", Type = "cash", BranchId = store.Id, Currency = "IRR", Balance = 1_000_000m });
                var dst = await finance.CreateAccountAsync(new CreateFinanceAccountDto { Name = "HQ Bank", Type = "bank", BranchId = hq.Id, Currency = "IRR", Balance = 0m });
                var reg = await finance.CreateRegisterAsync(new CreateCashRegisterDto { BranchId = store.Id, Name = "Reg 1", Code = "R1", FinanceAccountId = src.Id });
                srcId = src.Id;
                dstId = dst.Id;
                regId = reg.Id;
            }

            // 1. Concurrent open shift: exactly one succeeds, one fails
            var openResults = await Task.WhenAll(
                TryOpenShiftAsync(options, mockCache.Object, regId),
                TryOpenShiftAsync(options, mockCache.Object, regId));
            Assert.Single(openResults, r => r);
            Assert.Single(openResults, r => !r);

            // 2. 6 concurrent transfers of 100,000 each -> exact src = 400,000, dst = 600,000, 6 unique TR refs
            var transferTasks = Enumerable.Range(1, 6).Select(i => Task.Run(async () =>
            {
                using var db = new SqlitePosTestDbContext(options);
                var finance = new FinanceService(new UnitOfWork(db, mockCache.Object));
                return await finance.CreateInterBranchTransferAsync(new CreateInterBranchTransferDto
                {
                    SourceAccountId = srcId,
                    DestinationAccountId = dstId,
                    Amount = 100_000m,
                    IdempotencyKey = $"conc-tr-{i}"
                });
            })).ToArray();

            var transfers = await Task.WhenAll(transferTasks);
            Assert.Equal(6, transfers.Select(t => t.TransferReference).Distinct().Count());

            using (var verifyDb = new SqlitePosTestDbContext(options))
            {
                Assert.Equal(400_000m, (await verifyDb.FinanceAccounts.FirstAsync(a => a.Id == srcId)).CurrentBalance);
                Assert.Equal(600_000m, (await verifyDb.FinanceAccounts.FirstAsync(a => a.Id == dstId)).CurrentBalance);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile)) File.Delete(dbFile);
        }
    }

    private static async Task<bool> TryOpenShiftAsync(DbContextOptions<AppDbContext> options, IDistributedCache cache, string registerId)
    {
        try
        {
            using var db = new SqlitePosTestDbContext(options);
            var finance = new FinanceService(new UnitOfWork(db, cache));
            await finance.OpenShiftAsync(new OpenCashierShiftDto { RegisterId = registerId, OpeningFloat = 100_000m });
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException)
        {
            return false;
        }
    }

    private sealed class SqlitePosTestDbContext : AppDbContext
    {
        public SqlitePosTestDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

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
