using Application.DTOs;
using Application.Helper;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;

namespace UnitTests;

public class FinanceServiceTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly FinanceService _financeService;

    public FinanceServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);

        var mockCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockCache.Object);

        _financeService = new FinanceService(_unitOfWork);
    }

    [Fact]
    public async Task BranchCrud_WorksSuccessfully()
    {
        // Act - Create Branch
        var created = await _financeService.CreateBranchAsync(new CreateFinanceBranchDto
        {
            Name = "Hypermarket West",
            Code = "HYPER-W",
            Type = "chain_store",
            City = "Shiraz",
            Manager = "Ali Rezaei",
            IsActive = true
        });

        // Assert
        Assert.NotNull(created);
        Assert.Equal("HYPER-W", created.Code);
        Assert.Equal(FinanceBranchType.ChainStore, created.Type);

        // Act - Update Branch
        var updated = await _financeService.UpdateBranchAsync(created.Id, new UpdateFinanceBranchDto
        {
            Name = "Hypermarket West Updated",
            City = "Isfahan"
        });

        Assert.NotNull(updated);
        Assert.Equal("Hypermarket West Updated", updated.Name);
        Assert.Equal("Isfahan", updated.City);

        // List branches
        var branches = await _financeService.GetBranchesAsync();
        Assert.Contains(branches, b => b.Code == "HYPER-W");
    }

    [Fact]
    public async Task AccountCrud_CreatesAccountAndBindsToDefaults()
    {
        await _financeService.EnsureDefaultsAsync();

        var created = await _financeService.CreateAccountAsync(new CreateFinanceAccountDto
        {
            Name = "Mellat Bank Gateway",
            AccountNumber = "IR123456789",
            Type = "gateway",
            Currency = "IRR",
            Balance = 100_000m,
            IsActive = true
        });

        Assert.NotNull(created);
        Assert.Equal(FinanceAccountType.PaymentGateway, created.Type);
        Assert.Equal(100_000m, created.Balance);

        var accounts = await _financeService.GetAccountsAsync();
        Assert.Contains(accounts, a => a.Id == created.Id);
    }

    [Fact]
    public async Task CostCenter_CreateAndList()
    {
        var created = await _financeService.CreateCostCenterAsync(new CreateCostCenterDto
        {
            Code = "CC-IT",
            Name = "IT & Infrastructure"
        });

        Assert.NotNull(created);
        Assert.Equal("CC-IT", created.Code);

        var list = await _financeService.GetCostCentersAsync();
        Assert.Contains(list, cc => cc.Code == "CC-IT");
    }

    [Fact]
    public async Task ChartOfAccount_CreateAndUniqueness()
    {
        await _financeService.EnsureDefaultsAsync();

        var created = await _financeService.CreateChartOfAccountAsync(new CreateChartOfAccountDto
        {
            Code = "6100",
            Name = "Marketing Expense",
            Nature = "expense"
        });

        Assert.NotNull(created);
        Assert.Equal("6100", created.Code);
        Assert.Equal("expense", created.Nature);

        // Adding duplicate code throws exception
        await Assert.ThrowsAsync<InvalidOperationException>(() => _financeService.CreateChartOfAccountAsync(new CreateChartOfAccountDto
        {
            Code = "6100",
            Name = "Marketing Expense Duplicate",
            Nature = "expense"
        }));
    }

    [Fact]
    public async Task CreateJournalEntry_ValidBalancedEntry_Succeeds()
    {
        await _financeService.EnsureDefaultsAsync();
        var accounts = await _financeService.GetChartOfAccountsAsync();
        var cashAccount = accounts.First(a => a.Code == "1100");
        var revenueAccount = accounts.First(a => a.Code == "4000");

        var request = new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Description = "Manual cash sale entry",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = cashAccount.Id, Debit = 500_000m, Credit = 0m, Description = "Cash received" },
                new() { AccountId = revenueAccount.Id, Debit = 0m, Credit = 500_000m, Description = "Sales revenue recorded" }
            }
        };

        var entry = await _financeService.CreateJournalEntryAsync(request);

        Assert.NotNull(entry);
        Assert.Equal(500_000m, entry.TotalDebit);
        Assert.Equal(500_000m, entry.TotalCredit);
        Assert.Equal("posted", entry.Status);

        var cashAfter = (await _financeService.GetAccountsAsync()).First(a => a.Id == "default-cash");
        Assert.Equal(500_000m, cashAfter.CurrentBalance);

        // Check trial balance reflects turnover
        var trial = await _financeService.GetTrialBalanceAsync();
        var cashTrial = trial.First(t => t.AccountCode == "1100");
        Assert.True(cashTrial.TurnoverDebit >= 500_000m);
    }

    [Fact]
    public async Task CreateJournalEntry_UnbalancedEntry_ThrowsInvalidOperationException()
    {
        await _financeService.EnsureDefaultsAsync();
        var accounts = await _financeService.GetChartOfAccountsAsync();
        var cashAccount = accounts.First(a => a.Code == "1100");
        var revenueAccount = accounts.First(a => a.Code == "4000");

        var request = new CreateJournalEntryDto
        {
            Description = "Unbalanced entry",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = cashAccount.Id, Debit = 500_000m, Credit = 0m },
                new() { AccountId = revenueAccount.Id, Debit = 0m, Credit = 400_000m }
            }
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => _financeService.CreateJournalEntryAsync(request));
    }

    [Fact]
    public async Task RecurringBill_CreateToggleAutoPayAndPay()
    {
        await _financeService.EnsureDefaultsAsync();
        var defaultCash = (await _financeService.GetAccountsAsync()).First(a => a.Id == "default-cash");

        var bill = await _financeService.CreateBillAsync(new CreateRecurringBillDto
        {
            Name = "Store Electricity",
            Category = "utility",
            Amount = 250_000m,
            Cycle = "monthly",
            AccountId = defaultCash.Id,
            Vendor = "Tavanir"
        });

        Assert.NotNull(bill);
        Assert.Equal(250_000m, bill.Amount);
        Assert.Equal("utility", bill.Category);

        // Toggle auto pay
        var toggled = await _financeService.ToggleBillAutoPayAsync(bill.Id, true);
        Assert.NotNull(toggled);
        Assert.True(toggled.AutoPay);

        // Pay bill
        var payResult = await _financeService.PayBillAsync(bill.Id, new PayBillDto
        {
            AccountId = defaultCash.Id,
            Note = "Paid via online banking"
        });

        Assert.True(payResult.Success);
        Assert.NotNull(payResult.TransactionId);

        // Verify balance was deducted
        var cashAfterPay = (await _financeService.GetAccountsAsync()).First(a => a.Id == "default-cash");
        Assert.Equal(-250_000m, cashAfterPay.Balance);
    }

    [Fact]
    public async Task Payroll_CreatePayAndRunCycle()
    {
        await _financeService.EnsureDefaultsAsync();
        var defaultCash = (await _financeService.GetAccountsAsync()).First(a => a.Id == "default-cash");

        // 1. Create payroll entries
        var emp1 = await _financeService.CreatePayrollEntryAsync(new CreatePayrollEntryDto
        {
            EmployeeName = "Reza Moradi",
            BaseSalary = 10_000_000m,
            Bonus = 1_000_000m,
            Deductions = 500_000m,
            Period = "1404-03",
            BranchId = "default-branch"
        });

        Assert.NotNull(emp1);
        Assert.Equal(10_500_000m, emp1.NetPay);

        var emp2 = await _financeService.CreatePayrollEntryAsync(new CreatePayrollEntryDto
        {
            EmployeeName = "Sara Ghasemi",
            BaseSalary = 12_000_000m,
            Period = "1404-03",
            BranchId = "default-branch"
        });

        Assert.NotNull(emp2);
        Assert.Equal(12_000_000m, emp2.NetPay);

        // 2. Pay single employee
        var singlePay = await _financeService.PayPayrollEntryAsync(emp1.Id, new PayPayrollEntryDto
        {
            AccountId = defaultCash.Id,
            Note = "Direct bank deposit"
        });

        Assert.True(singlePay.Success);

        // 3. Run cycle for remaining
        var cycleResult = await _financeService.RunPayrollCycleAsync(new RunPayrollCycleDto
        {
            Period = "1404-03",
            BranchId = "default-branch",
            AccountId = defaultCash.Id
        });

        Assert.True(cycleResult.Success);
        Assert.Equal(1, cycleResult.ProcessedCount);
        Assert.Equal(12_000_000m, cycleResult.TotalAmount);
    }

    [Fact]
    public async Task Transactions_PagedQueryWithSearchAndFilters()
    {
        await _financeService.EnsureDefaultsAsync();

        await _financeService.CreateTransactionAsync(new CreateFinancialTransactionDto
        {
            Amount = 150_000m,
            FinanceAccountId = "default-cash",
            Type = "sale",
            Description = "Counter Sale A",
            AutoPost = true
        });

        await _financeService.CreateTransactionAsync(new CreateFinancialTransactionDto
        {
            Amount = 250_000m,
            FinanceAccountId = "default-cash",
            Type = "purchase",
            Description = "Supplier Purchase B",
            AutoPost = true
        });

        var paged = await _financeService.GetTransactionsPagedAsync(new TransactionQueryParams
        {
            PageIndex = 1,
            PageSize = 10,
            Search = "Supplier"
        });

        Assert.NotNull(paged);
        Assert.Equal(1, paged.TotalCount);
        Assert.Equal("purchase", paged.Items[0].Type);
    }

    [Fact]
    public async Task ParallelFinanceGetEndpoints_AreStrictlyReadOnly_AndDoNotFailWithDuplicateKeys()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        using (var setupDb = CreateSqliteFinanceDbContext(options))
        {
            setupDb.Database.EnsureCreated();
        }

        var mockCache = new Mock<IDistributedCache>();

        // 1. Before startup seeding, 5 parallel GET requests must remain strictly read-only (0 inserts, 0 errors).
        var preSeedTasks = new Task[]
        {
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                Assert.Empty(await svc.GetBranchesAsync());
            }),
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                var overview = await svc.GetOverviewAsync();
                Assert.Equal(0, overview.BranchCount);
            }),
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                Assert.Empty(await svc.GetTransactionsAsync());
            }),
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                Assert.Equal(14, (await svc.GetCashFlowAsync()).Count);
            }),
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                Assert.Empty(await svc.GetBranchPerformanceAsync());
            })
        };
        await Task.WhenAll(preSeedTasks);

        using (var verifyEmptyDb = CreateSqliteFinanceDbContext(options))
        {
            Assert.Equal(0, await verifyEmptyDb.FinanceTenants.CountAsync());
            Assert.Equal(0, await verifyEmptyDb.FinanceBranches.CountAsync());
            Assert.Equal(0, await verifyEmptyDb.ChartOfAccounts.CountAsync());
        }

        // 2. Startup seeder populates defaults once; subsequent parallel GET requests return seeded data cleanly.
        using (var seedDb = CreateSqliteFinanceDbContext(options))
        {
            var seeder = new DatabaseSeeder(seedDb, new PasswordHasher());
            await seeder.SeedFinanceDefaultsAsync();
        }

        var postSeedTasks = new Task[]
        {
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                var branches = await svc.GetBranchesAsync();
                Assert.Single(branches, b => b.Id == "default-branch");
            }),
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                var overview = await svc.GetOverviewAsync();
                Assert.Equal(2, overview.BranchCount);
            }),
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                Assert.Empty(await svc.GetTransactionsAsync());
            }),
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                Assert.Equal(14, (await svc.GetCashFlowAsync()).Count);
            }),
            Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                var perf = await svc.GetBranchPerformanceAsync();
                Assert.Single(perf, p => p.BranchId == "default-branch");
            })
        };
        await Task.WhenAll(postSeedTasks);
    }

    [Fact]
    public async Task EnsureDefaultsAsync_ConcurrentCallsAndPartialState_AreThreadSafeAndIdempotent()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"finance-seed-{Guid.NewGuid():N}.db");
        try
        {
            var connStr = $"Data Source={dbFile}";
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connStr)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .Options;

            // Create schema and seed partial state (default-tenant + ChartOfAccount 4000 already present)
            using (var partialDb = CreateSqliteFinanceDbContext(options))
            {
                partialDb.Database.EnsureCreated();
                await partialDb.FinanceTenants.AddAsync(new FinanceTenant
                {
                    Id = FinanceDefaults.TenantId,
                    Code = "DEFAULT",
                    Name = "Default Retail Tenant",
                    BaseCurrency = FinanceCurrency.IRR,
                    IsActive = true
                });
                await partialDb.ChartOfAccounts.AddAsync(new ChartOfAccount
                {
                    Id = "existing-4000",
                    TenantId = FinanceDefaults.TenantId,
                    Code = "4000",
                    Name = "Sales Revenue",
                    Type = LedgerAccountType.Revenue,
                    NormalBalance = LedgerAccountNormalBalance.Credit,
                    IsPostingAllowed = true,
                    IsSystemAccount = true,
                    IsActive = true
                });
                await partialDb.SaveChangesAsync();
            }

            var mockCache = new Mock<IDistributedCache>();

            // Fire 8 concurrent EnsureDefaultsAsync calls against the same relational DB with partial state
            var concurrentSeeds = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            {
                using var db = CreateSqliteFinanceDbContext(options);
                var svc = new FinanceService(new UnitOfWork(db, mockCache.Object));
                await svc.EnsureDefaultsAsync();
            })).ToArray();

            await Task.WhenAll(concurrentSeeds);

            using (var verifyDb = CreateSqliteFinanceDbContext(options))
            {
                Assert.Equal(1, await verifyDb.FinanceTenants.CountAsync(t => t.Id == FinanceDefaults.TenantId));
                Assert.Equal(1, await verifyDb.FinanceBranches.CountAsync(b => b.Id == "default-branch"));
                Assert.Equal(1, await verifyDb.FinanceBranches.CountAsync(b => b.Id == "online-store-branch"));
                Assert.Equal(14, await verifyDb.ChartOfAccounts.CountAsync(c => c.TenantId == FinanceDefaults.TenantId));
                Assert.Equal(1, await verifyDb.ChartOfAccounts.CountAsync(c => c.TenantId == FinanceDefaults.TenantId && c.Code == "1200"));
                Assert.Equal(1, await verifyDb.ChartOfAccounts.CountAsync(c => c.TenantId == FinanceDefaults.TenantId && c.Code == "4000"));
                Assert.Equal(1, await verifyDb.ChartOfAccounts.CountAsync(c => c.TenantId == FinanceDefaults.TenantId && c.Code == "4200"));
                Assert.Equal(1, await verifyDb.ChartOfAccounts.CountAsync(c => c.TenantId == FinanceDefaults.TenantId && c.Code == "5900"));
                Assert.Equal(1, await verifyDb.FinanceAccounts.CountAsync(a => a.Id == "default-cash"));
                Assert.Equal(1, await verifyDb.FinanceAccounts.CountAsync(a => a.Id == "online-gateway"));
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbFile))
            {
                File.Delete(dbFile);
            }
        }
    }

    [Fact]
    public async Task InventoryPurchase_SupplierCreditAndSettlement_PostsBalancedApAndFiltersOverdue()
    {
        await _financeService.EnsureDefaultsAsync();

        var category = new Category { Name = "Grocery", Description = "Grocery", IsTaxExempt = false };
        var brand = new Brand { Name = "BrandA", Description = "BrandA" };
        var supplier = new Supplier { Name = "Supplier One", Phone = "021-1111" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Suppliers.Add(supplier);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "Rice Bag",
            Description = "10kg",
            StorageLocationNote = "",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();

        var inventoryService = new InventoryService(_unitOfWork, _financeService);
        var createdInput = await inventoryService.RegisterInputAsync(new InventoryInputDto
        {
            ProductId = product.Id,
            Quantity = 10,
            BatchNumber = "BATCH-AP-1",
            CostPrice = 50_000m,
            SalePrice = 80_000m,
            Currency = "IRR",
            SupplierId = supplier.Id,
            PaymentMode = InventoryPaymentMode.SupplierCredit,
            BranchId = "default-branch",
            DueDate = DateTime.UtcNow.AddDays(-2),
            InvoiceNumber = "INV-AP-1"
        });

        Assert.True(createdInput.Id > 0);

        var purchaseJe = await _dbContext.JournalEntries
            .Include(j => j.Lines)
            .ThenInclude(l => l.LedgerAccount)
            .SingleAsync(j => j.SourceDocumentType == FinanceSourceDocumentType.SupplierInvoice && j.SourceDocumentId == createdInput.Id.ToString());

        Assert.Equal(500_000m, purchaseJe.TotalDebit);
        Assert.Equal(500_000m, purchaseJe.TotalCredit);
        Assert.Equal(500_000m, purchaseJe.Lines.Single(l => l.LedgerAccount!.Code == "1300").DebitAmount);
        Assert.Equal(500_000m, purchaseJe.Lines.Single(l => l.LedgerAccount!.Code == "2100").CreditAmount);

        var overduePayables = await _financeService.GetPayablesAsync(
            branchId: "default-branch",
            supplierId: supplier.Id,
            overdueOnly: true);
        var payable = Assert.Single(overduePayables);
        Assert.Equal(500_000m, payable.OriginalAmount);
        Assert.Equal(500_000m, payable.RemainingAmount);
        Assert.Equal(SupplierPayableStatus.Overdue, payable.Status);
        Assert.True(payable.IsOverdue);
        Assert.Equal("INV-AP-1", payable.InvoiceNumber);

        // Partial payment
        var partial = await _financeService.PaySupplierPayableAsync(payable.Id, new PaySupplierPayableDto
        {
            Amount = 200_000m,
            Currency = FinanceCurrency.IRR,
            FinanceAccountId = "default-cash",
            PaymentMethod = FinancePaymentMethod.Cash,
            Note = "First installment"
        });
        Assert.Equal(200_000m, partial.Payable.PaidAmount);
        Assert.Equal(300_000m, partial.Payable.RemainingAmount);
        Assert.Equal(SupplierPayableStatus.Overdue, partial.Payable.Status);
        Assert.True(partial.Payable.IsOverdue);
        var persistedPartialPayable = await _dbContext.SupplierPayables.SingleAsync(p => p.Id == payable.Id);
        Assert.Equal(SupplierPayableStatus.Overdue, persistedPartialPayable.Status);

        var cashAfterPartial = (await _financeService.GetAccountsAsync()).Single(a => a.Id == "default-cash");
        Assert.Equal(-200_000m, cashAfterPartial.CurrentBalance);

        // Overpayment rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() => _financeService.PaySupplierPayableAsync(payable.Id, new PaySupplierPayableDto
        {
            Amount = 350_000m,
            Currency = FinanceCurrency.IRR,
            FinanceAccountId = "default-cash",
            PaymentMethod = FinancePaymentMethod.Cash
        }));

        // Full remaining payment
        var settled = await _financeService.PaySupplierPayableAsync(payable.Id, new PaySupplierPayableDto
        {
            Amount = 300_000m,
            Currency = FinanceCurrency.IRR,
            FinanceAccountId = "default-cash",
            PaymentMethod = FinancePaymentMethod.Cash,
            Note = "Final settlement"
        });
        Assert.Equal(500_000m, settled.Payable.PaidAmount);
        Assert.Equal(0m, settled.Payable.RemainingAmount);
        Assert.Equal(SupplierPayableStatus.Settled, settled.Payable.Status);

        Assert.Empty(await _financeService.GetPayablesAsync(supplierId: supplier.Id, overdueOnly: true));
        Assert.Single(await _financeService.GetPayablesAsync(supplierId: supplier.Id, status: SupplierPayableStatus.Settled));

        // AP settlements must not double-count as operating expense in Overview
        var overview = await _financeService.GetOverviewAsync(branchId: "default-branch");
        Assert.Equal(0m, overview.TotalExpense);
    }

    [Fact]
    public async Task InventoryPurchase_PaidNow_CreditsCashAccountWithoutPayable()
    {
        await _financeService.EnsureDefaultsAsync();

        var category = new Category { Name = "Electronics", Description = "Elec" };
        var brand = new Brand { Name = "BrandB", Description = "BrandB" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "USB Cable",
            Description = "1m",
            StorageLocationNote = "",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();

        var inventoryService = new InventoryService(_unitOfWork, _financeService);
        var createdInput = await inventoryService.RegisterInputAsync(new InventoryInputDto
        {
            ProductId = product.Id,
            Quantity = 6,
            BatchNumber = "BATCH-CASH-1",
            CostPrice = 50_000m,
            SalePrice = 90_000m,
            Currency = "IRR",
            PaymentMode = InventoryPaymentMode.PaidNow,
            FinanceAccountId = "default-cash",
            BranchId = "default-branch"
        });

        var purchaseJe = await _dbContext.JournalEntries
            .Include(j => j.Lines)
            .ThenInclude(l => l.LedgerAccount)
            .SingleAsync(j => j.SourceDocumentType == FinanceSourceDocumentType.PurchaseOrder && j.SourceDocumentId == createdInput.Id.ToString());

        Assert.Equal(300_000m, purchaseJe.Lines.Single(l => l.LedgerAccount!.Code == "1300").DebitAmount);
        Assert.Equal(300_000m, purchaseJe.Lines.Single(l => l.LedgerAccount!.Code == "1100").CreditAmount);

        var cash = (await _financeService.GetAccountsAsync()).Single(a => a.Id == "default-cash");
        Assert.Equal(-300_000m, cash.CurrentBalance);
        Assert.Empty(await _financeService.GetPayablesAsync());
    }

    [Fact]
    public async Task CustomerReceivables_RecordSettleAndOverdueFilters_ExcludeSettlementFromRevenue()
    {
        await _financeService.EnsureDefaultsAsync();

        var customer = new User
        {
            Id = "cust-ar-1",
            FirstName = "Sara",
            LastName = "Ahmadi",
            Email = "sara@example.com",
            PhoneNumber = "09120000001",
            Username = "sara",
            PasswordHash = "",
            IsActive = true
        };
        var category = new Category { Name = "Home", Description = "Home" };
        var brand = new Brand { Name = "BrandC", Description = "BrandC" };
        _dbContext.Users.Add(customer);
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "Lamp",
            Description = "Desk lamp",
            StorageLocationNote = "",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();

        var order = new Order
        {
            Id = "ord-ar-1",
            CustomerId = customer.Id,
            BranchId = "default-branch",
            RowVersion = new byte[] { 0, 0, 0, 1 },
            ShippingAddress = new ShippingAddress { AddressLine1 = "1 St", Street = "1 St", City = "Tehran", State = "Tehran", PostalCode = "11111", Country = "Iran" },
            Items = new List<OrderItem> { new OrderItem { ProductId = product.Id, Quantity = 1, UnitPrice = 500_000m } }
        };
        _dbContext.Orders.Add(order);
        await _dbContext.SaveChangesAsync();

        var created = await _financeService.RecordCustomerCreditsAsync(new[]
        {
            new RecordCustomerCreditDto
            {
                OrderId = order.Id,
                CustomerId = customer.Id,
                BranchId = "default-branch",
                PaymentId = "pay-credit-1",
                Amount = 500_000m,
                Currency = FinanceCurrency.IRR,
                DueDate = DateTime.UtcNow.AddDays(-1)
            }
        });
        var rec = Assert.Single(created);
        Assert.Equal(CustomerReceivableStatus.Overdue, rec.Status);
        Assert.True(rec.IsOverdue);

        var arJe = await _dbContext.JournalEntries
            .Include(j => j.Lines)
            .ThenInclude(l => l.LedgerAccount)
            .SingleAsync(j => j.Id == rec.JournalEntryId);
        Assert.Equal(500_000m, arJe.Lines.Single(l => l.LedgerAccount!.Code == "1200").DebitAmount);
        Assert.Equal(500_000m, arJe.Lines.Single(l => l.LedgerAccount!.Code == "4000").CreditAmount);

        Assert.Single(await _financeService.GetReceivablesAsync(customerId: customer.Id, overdueOnly: true));

        // Partial settlement
        var partial = await _financeService.SettleReceivableAsync(rec.Id, new SettleReceivableDto
        {
            Amount = 200_000m,
            Currency = FinanceCurrency.IRR,
            FinanceAccountId = "default-cash",
            PaymentMethod = FinancePaymentMethod.Cash,
            Note = "Partial AR payment"
        });
        Assert.Equal(200_000m, partial.Receivable.PaidAmount);
        Assert.Equal(300_000m, partial.Receivable.RemainingAmount);
        Assert.Equal(CustomerReceivableStatus.Overdue, partial.Receivable.Status);
        Assert.True(partial.Receivable.IsOverdue);
        var persistedPartialReceivable = await _dbContext.CustomerReceivables.SingleAsync(r => r.Id == rec.Id);
        Assert.Equal(CustomerReceivableStatus.Overdue, persistedPartialReceivable.Status);

        // Overpayment rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() => _financeService.SettleReceivableAsync(rec.Id, new SettleReceivableDto
        {
            Amount = 350_000m,
            Currency = FinanceCurrency.IRR,
            FinanceAccountId = "default-cash",
            PaymentMethod = FinancePaymentMethod.Cash
        }));

        // Full remaining settlement
        var settled = await _financeService.SettleReceivableAsync(rec.Id, new SettleReceivableDto
        {
            Amount = 300_000m,
            Currency = FinanceCurrency.IRR,
            FinanceAccountId = "default-cash",
            PaymentMethod = FinancePaymentMethod.BankTransfer,
            Note = "Final AR settlement"
        });
        Assert.Equal(CustomerReceivableStatus.Settled, settled.Receivable.Status);
        Assert.Equal(0m, settled.Receivable.RemainingAmount);
        Assert.Empty(await _financeService.GetReceivablesAsync(customerId: customer.Id, overdueOnly: true));

        var cash = (await _financeService.GetAccountsAsync()).Single(a => a.Id == "default-cash");
        Assert.Equal(500_000m, cash.CurrentBalance);

        // AR settlement must not inflate income overview
        var overview = await _financeService.GetOverviewAsync(branchId: "default-branch");
        Assert.Equal(0m, overview.TotalIncome);
    }

    [Fact]
    public async Task FinancialStatements_IncomeStatementAndBalanceSheet_AreAccurateAndBalanced()
    {
        await _financeService.EnsureDefaultsAsync();

        var secondBranch = await _financeService.CreateBranchAsync(new CreateFinanceBranchDto
        {
            Name = "Branch Two",
            Code = "BR-2",
            Type = "chain_store",
            City = "Mashhad",
            IsActive = true
        });

        var coa = await _dbContext.ChartOfAccounts
            .Where(a => a.TenantId == FinanceDefaults.TenantId)
            .ToDictionaryAsync(a => a.Code, a => a.Id);

        var baseDate = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
        var dateStr = baseDate.ToString("yyyy-MM-dd");

        // 1) Owner equity injection: DR 1100 2,000,000 / CR 3000 2,000,000
        await _financeService.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Date = dateStr,
            Description = "Opening capital",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = coa["1100"], Debit = 2_000_000m },
                new() { AccountId = coa["3000"], Credit = 2_000_000m }
            }
        });

        // 2) Inventory purchase on supplier credit: DR 1300 600,000 / CR 2100 600,000
        await _financeService.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Date = dateStr,
            Description = "Stock purchase on credit",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = coa["1300"], Debit = 600_000m },
                new() { AccountId = coa["2100"], Credit = 600_000m }
            }
        });

        // 3) Sale with shipping & VAT: DR 1100 1,190,000 / CR 4000 1,000,000 + CR 4200 100,000 + CR 2200 90,000
        await _financeService.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Date = dateStr,
            Description = "Taxed order sale",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = coa["1100"], Debit = 1_190_000m },
                new() { AccountId = coa["4000"], Credit = 1_000_000m },
                new() { AccountId = coa["4200"], Credit = 100_000m },
                new() { AccountId = coa["2200"], Credit = 90_000m }
            }
        });

        // 4) Sales return: DR 4100 100,000 / CR 1100 100,000
        await _financeService.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Date = dateStr,
            Description = "Customer return",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = coa["4100"], Debit = 100_000m },
                new() { AccountId = coa["1100"], Credit = 100_000m }
            }
        });

        // 5) COGS: DR 5300 400,000 / CR 1300 400,000
        await _financeService.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Date = dateStr,
            Description = "Order COGS",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = coa["5300"], Debit = 400_000m },
                new() { AccountId = coa["1300"], Credit = 400_000m }
            }
        });

        // 6) Operating expense (Salaries): DR 5100 150,000 / CR 1100 150,000
        await _financeService.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = "default-branch",
            Date = dateStr,
            Description = "Payroll expense",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = coa["5100"], Debit = 150_000m },
                new() { AccountId = coa["1100"], Credit = 150_000m }
            }
        });

        // 7) Sale on second branch (must be excluded when filtering default-branch)
        await _financeService.CreateJournalEntryAsync(new CreateJournalEntryDto
        {
            BranchId = secondBranch.Id,
            Date = dateStr,
            Description = "Branch 2 credit sale",
            Lines = new List<CreateJournalEntryLineDto>
            {
                new() { AccountId = coa["1200"], Debit = 200_000m },
                new() { AccountId = coa["4000"], Credit = 200_000m }
            }
        });

        var income = await _financeService.GetIncomeStatementAsync(
            branchId: "default-branch",
            from: new DateTime(2026, 6, 1),
            to: new DateTime(2026, 6, 30));

        Assert.Equal(1_000_000m, income.GrossSales);
        Assert.Equal(100_000m, income.SalesReturns);
        Assert.Equal(900_000m, income.NetSales);
        Assert.Equal(100_000m, income.ShippingRevenue);
        Assert.Equal(400_000m, income.COGS);
        Assert.Equal(600_000m, income.GrossProfit);
        Assert.Equal(60.00m, income.GrossMarginPercent);
        Assert.Equal(150_000m, income.TotalOperatingExpenses);
        Assert.Equal(450_000m, income.NetProfit);
        Assert.Single(income.OperatingExpenses);
        Assert.Equal("5100", income.OperatingExpenses[0].AccountCode);
        Assert.DoesNotContain(income.OperatingExpenses, e => e.AccountCode == "5300");

        var branchBalanceSheet = await _financeService.GetBalanceSheetAsync(
            branchId: "default-branch",
            asOf: new DateTime(2026, 6, 30));

        Assert.True(branchBalanceSheet.IsBalanced);
        Assert.Equal(branchBalanceSheet.TotalAssets, branchBalanceSheet.TotalLiabilitiesAndEquity);
        // Assets: Cash (2,000,000 + 1,190,000 - 100,000 - 150,000 = 2,940,000) + Inventory (600,000 - 400,000 = 200,000) = 3,140,000
        Assert.Equal(3_140_000m, branchBalanceSheet.TotalAssets);
        // Liabilities: AP 600,000 + VAT 90,000 = 690,000
        Assert.Equal(690_000m, branchBalanceSheet.TotalLiabilities);
        // Equity: Capital 2,000,000 + Current Retained Earnings 450,000 = 2,450,000
        Assert.Equal(2_450_000m, branchBalanceSheet.TotalEquity);
        Assert.Equal(450_000m, branchBalanceSheet.Equity.Single(e => e.AccountCode == "3999").Balance);

        // Unfiltered balance sheet includes branch 2
        var consolidatedBalanceSheet = await _financeService.GetBalanceSheetAsync(asOf: new DateTime(2026, 6, 30));
        Assert.True(consolidatedBalanceSheet.IsBalanced);
        Assert.Equal(3_340_000m, consolidatedBalanceSheet.TotalAssets);
        Assert.Equal(650_000m, consolidatedBalanceSheet.Equity.Single(e => e.AccountCode == "3999").Balance);

        // Date filter before entries returns empty statements
        var priorIncome = await _financeService.GetIncomeStatementAsync(
            from: new DateTime(2026, 5, 1),
            to: new DateTime(2026, 5, 31));
        Assert.Equal(0m, priorIncome.GrossSales);
        Assert.Equal(0m, priorIncome.NetProfit);
    }

    private sealed class SqliteFinanceTestDbContext : AppDbContext
    {
        public SqliteFinanceTestDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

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

    private static AppDbContext CreateSqliteFinanceDbContext(DbContextOptions<AppDbContext> options) =>
        new SqliteFinanceTestDbContext(options);

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
