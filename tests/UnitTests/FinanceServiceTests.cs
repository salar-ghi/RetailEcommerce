using Application.DTOs;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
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

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
