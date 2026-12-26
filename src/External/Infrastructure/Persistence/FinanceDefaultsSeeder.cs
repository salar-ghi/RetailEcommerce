using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Application.DTOs;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Persistence;

/// <summary>
/// Thread-safe, idempotent initializer for default finance metadata (tenant, branch,
/// chart of accounts, and default cash account). Designed for startup initialization
/// and concurrency-safe fallback on write paths without poisoning scoped DbContexts.
/// </summary>
public static class FinanceDefaultsSeeder
{
    private const string CashAccountCode = "1100";
    private const string InventoryAccountCode = "1300";
    private const string RevenueAccountCode = "4000";
    private const string ExpenseAccountCode = "5000";
    private const string DefaultBranchId = "default-branch";
    private const string DefaultCashAccountId = "default-cash";
    private const string DefaultOnlineBranchId = "online-store-branch";
    private const string DefaultOnlineGatewayAccountId = "online-gateway";

    private static readonly SemaphoreSlim _seedLock = new(1, 1);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _tenantLocks = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, bool> _initialized = new(StringComparer.Ordinal);

    private static readonly (string Code, string Name, LedgerAccountType Type, LedgerAccountNormalBalance NormalBalance)[] DefaultAccounts =
    {
        (CashAccountCode, "Cash and Bank", LedgerAccountType.Asset, LedgerAccountNormalBalance.Debit),
        ("1200", "Accounts Receivable", LedgerAccountType.Asset, LedgerAccountNormalBalance.Debit),
        (InventoryAccountCode, "Inventory", LedgerAccountType.Asset, LedgerAccountNormalBalance.Debit),
        ("2100", "Accounts Payable", LedgerAccountType.Liability, LedgerAccountNormalBalance.Credit),
        ("2200", "VAT Payable", LedgerAccountType.Liability, LedgerAccountNormalBalance.Credit),
        ("3000", "Owner Equity", LedgerAccountType.Equity, LedgerAccountNormalBalance.Credit),
        (RevenueAccountCode, "Sales Revenue", LedgerAccountType.Revenue, LedgerAccountNormalBalance.Credit),
        ("4100", "Sales Returns & Allowances", LedgerAccountType.ContraRevenue, LedgerAccountNormalBalance.Debit),
        ("4200", "Shipping Revenue", LedgerAccountType.Revenue, LedgerAccountNormalBalance.Credit),
        (ExpenseAccountCode, "Operating Expense", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit),
        ("5100", "Payroll Expense", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit),
        ("5200", "Bill Expense", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit),
        ("5300", "Cost of Goods Sold", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit),
        ("5900", "Cash Over/Short", LedgerAccountType.Expense, LedgerAccountNormalBalance.Debit)
    };

    public static async Task EnsureDefaultsAsync(
        AppDbContext context,
        string tenantId = FinanceDefaults.TenantId,
        bool forceVerify = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId)
            ? FinanceDefaults.TenantId
            : tenantId.Trim();

        var isPersistentRelational = IsPersistentRelationalStore(context);
        var storeKey = GetStoreKey(context, isPersistentRelational);
        var lockKey = $"{storeKey}|{normalizedTenantId}";

        if (!forceVerify && isPersistentRelational && _initialized.TryGetValue(lockKey, out var ready) && ready)
            return;

        var tenantLock = normalizedTenantId == FinanceDefaults.TenantId && !isPersistentRelational
            ? _seedLock
            : _tenantLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));

        await tenantLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceVerify && isPersistentRelational && _initialized.TryGetValue(lockKey, out ready) && ready)
                return;

            await SeedTenantDefaultsAsync(context, normalizedTenantId, cancellationToken);

            if (isPersistentRelational)
                _initialized[lockKey] = true;
        }
        finally
        {
            tenantLock.Release();
        }
    }

    private static async Task SeedTenantDefaultsAsync(
        AppDbContext context,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var isDefaultTenant = string.Equals(tenantId, FinanceDefaults.TenantId, StringComparison.Ordinal);
        var tenantCode = isDefaultTenant ? "DEFAULT" : tenantId.ToUpperInvariant();

        // 1. Ensure FinanceTenant row exists
        var tenantExists = await context.FinanceTenants
            .AnyAsync(x => x.Id == tenantId || (isDefaultTenant && x.Code == tenantCode), cancellationToken);

        if (!tenantExists)
        {
            var tenant = new FinanceTenant
            {
                Id = tenantId,
                Code = tenantCode,
                Name = isDefaultTenant ? "Default Retail Tenant" : tenantId,
                BaseCurrency = FinanceCurrency.IRR,
                IsActive = true,
                CreatedTime = now,
                ModifiedTime = now
            };
            await context.FinanceTenants.AddAsync(tenant, cancellationToken);
            await SaveIgnoringDuplicateKeyAsync(context, new object[] { tenant }, cancellationToken);
        }

        // 2. Ensure ChartOfAccounts default codes exist (per-key check against existing codes)
        var existingAccountCodes = (await context.ChartOfAccounts
            .Where(x => x.TenantId == tenantId)
            .Select(x => x.Code)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var newAccounts = new List<ChartOfAccount>();
        foreach (var (code, name, type, normalBalance) in DefaultAccounts)
        {
            if (!existingAccountCodes.Contains(code))
            {
                newAccounts.Add(new ChartOfAccount
                {
                    Id = Guid.NewGuid().ToString(),
                    TenantId = tenantId,
                    Code = code,
                    Name = name,
                    Type = type,
                    NormalBalance = normalBalance,
                    IsPostingAllowed = true,
                    IsSystemAccount = true,
                    IsActive = true,
                    CreatedTime = now,
                    ModifiedTime = now
                });
                existingAccountCodes.Add(code);
            }
        }

        if (newAccounts.Count > 0)
        {
            await context.ChartOfAccounts.AddRangeAsync(newAccounts, cancellationToken);
            var batchSaved = await SaveIgnoringDuplicateKeyAsync(context, newAccounts, cancellationToken);
            if (!batchSaved)
            {
                // Cross-process race on partial batch: insert each still-missing code individually.
                foreach (var account in newAccounts)
                {
                    if (!await context.ChartOfAccounts.AnyAsync(
                            x => x.TenantId == tenantId && x.Code == account.Code,
                            cancellationToken))
                    {
                        await context.ChartOfAccounts.AddAsync(account, cancellationToken);
                        await SaveIgnoringDuplicateKeyAsync(context, new object[] { account }, cancellationToken);
                    }
                }
            }
        }

        // 3 & 5. Ensure default & online store branches exist in a single query
        var branchId = isDefaultTenant ? DefaultBranchId : $"{tenantId}-default-branch";
        const string branchCode = "MAIN";
        var onlineBranchId = isDefaultTenant ? DefaultOnlineBranchId : $"{tenantId}-online-store-branch";
        const string onlineBranchCode = "ONLINE";

        var existingBranches = await context.FinanceBranches
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId &&
                        (x.Id == branchId || x.Code == branchCode || x.Id == onlineBranchId || x.Code == onlineBranchCode))
            .Select(x => new { x.Id, x.Code })
            .ToListAsync(cancellationToken);

        var existingBranchId = existingBranches
            .Where(x => x.Id == branchId || string.Equals(x.Code, branchCode, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Id)
            .FirstOrDefault();

        var existingOnlineBranchId = existingBranches
            .Where(x => x.Id == onlineBranchId || string.Equals(x.Code, onlineBranchCode, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Id)
            .FirstOrDefault();

        var newBranches = new List<FinanceBranch>();
        if (existingBranchId == null)
        {
            newBranches.Add(new FinanceBranch
            {
                Id = branchId,
                TenantId = tenantId,
                Code = branchCode,
                Name = "Main Store",
                Type = FinanceBranchType.Supermarket,
                City = "Tehran",
                IsActive = true,
                CreatedTime = now,
                ModifiedTime = now
            });
            existingBranchId = branchId;
        }

        if (existingOnlineBranchId == null)
        {
            newBranches.Add(new FinanceBranch
            {
                Id = onlineBranchId,
                TenantId = tenantId,
                Code = onlineBranchCode,
                Name = "Online Store",
                Type = FinanceBranchType.OnlineStore,
                City = "Online",
                IsActive = true,
                CreatedTime = now,
                ModifiedTime = now
            });
            existingOnlineBranchId = onlineBranchId;
        }

        if (newBranches.Count > 0)
        {
            await context.FinanceBranches.AddRangeAsync(newBranches, cancellationToken);
            var savedBranches = await SaveIgnoringDuplicateKeyAsync(context, newBranches, cancellationToken);
            if (!savedBranches)
            {
                foreach (var b in newBranches)
                {
                    if (!await context.FinanceBranches.AnyAsync(
                            x => x.Id == b.Id || (x.TenantId == tenantId && x.Code == b.Code),
                            cancellationToken))
                    {
                        await context.FinanceBranches.AddAsync(b, cancellationToken);
                        await SaveIgnoringDuplicateKeyAsync(context, new object[] { b }, cancellationToken);
                    }
                }
            }
        }

        // 4 & 6. Ensure default cash and online payment gateway accounts exist in a single query
        var cashAccountId = isDefaultTenant ? DefaultCashAccountId : $"{tenantId}-default-cash";
        var gatewayAccountId = isDefaultTenant ? DefaultOnlineGatewayAccountId : $"{tenantId}-online-gateway";
        var existingAccountIds = (await context.FinanceAccounts
            .AsNoTracking()
            .Where(x => x.Id == cashAccountId || x.Id == gatewayAccountId)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        if (!existingAccountIds.Contains(cashAccountId) || !existingAccountIds.Contains(gatewayAccountId))
        {
            var cashLedgerId = await context.ChartOfAccounts
                .Where(x => x.TenantId == tenantId && x.Code == CashAccountCode)
                .Select(x => x.Id)
                .FirstOrDefaultAsync(cancellationToken);

            if (!string.IsNullOrEmpty(cashLedgerId))
            {
                var newFinanceAccounts = new List<FinanceAccount>();
                if (!existingAccountIds.Contains(cashAccountId))
                {
                    newFinanceAccounts.Add(new FinanceAccount
                    {
                        Id = cashAccountId,
                        TenantId = tenantId,
                        BranchId = existingBranchId,
                        LedgerAccountId = cashLedgerId,
                        Name = "Main Cash / Bank",
                        Type = FinanceAccountType.Cash,
                        Currency = FinanceCurrency.IRR,
                        CurrentBalance = 0m,
                        RequiresReconciliation = true,
                        IsActive = true,
                        CreatedTime = now,
                        ModifiedTime = now
                    });
                }

                if (!existingAccountIds.Contains(gatewayAccountId))
                {
                    newFinanceAccounts.Add(new FinanceAccount
                    {
                        Id = gatewayAccountId,
                        TenantId = tenantId,
                        BranchId = existingOnlineBranchId,
                        LedgerAccountId = cashLedgerId,
                        Name = "Online Payment Gateway",
                        Type = FinanceAccountType.PaymentGateway,
                        Currency = FinanceCurrency.IRR,
                        CurrentBalance = 0m,
                        RequiresReconciliation = true,
                        IsActive = true,
                        CreatedTime = now,
                        ModifiedTime = now
                    });
                }

                if (newFinanceAccounts.Count > 0)
                {
                    await context.FinanceAccounts.AddRangeAsync(newFinanceAccounts, cancellationToken);
                    var savedAccounts = await SaveIgnoringDuplicateKeyAsync(context, newFinanceAccounts, cancellationToken);
                    if (!savedAccounts)
                    {
                        foreach (var acc in newFinanceAccounts)
                        {
                            if (!await context.FinanceAccounts.AnyAsync(x => x.Id == acc.Id, cancellationToken))
                            {
                                await context.FinanceAccounts.AddAsync(acc, cancellationToken);
                                await SaveIgnoringDuplicateKeyAsync(context, new object[] { acc }, cancellationToken);
                            }
                        }
                    }
                }
            }
        }
    }

    private static async Task<bool> SaveIgnoringDuplicateKeyAsync(
        AppDbContext context,
        IEnumerable<object> seededEntities,
        CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (IsDuplicateKeyException(ex))
        {
            var seededSet = new HashSet<object>(seededEntities);
            foreach (var entry in context.ChangeTracker.Entries().ToList())
            {
                if (entry.State == EntityState.Added && seededSet.Contains(entry.Entity))
                {
                    entry.State = EntityState.Detached;
                }
            }
            return false;
        }
    }

    private static bool IsDuplicateKeyException(DbUpdateException ex)
    {
        for (Exception? current = ex; current != null; current = current.InnerException)
        {
            if (current is SqlException sqlEx && (sqlEx.Number == 2627 || sqlEx.Number == 2601))
                return true;
        }

        var message = ex.InnerException?.Message ?? ex.Message;
        return message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)
            || message.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("PRIMARY KEY constraint", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPersistentRelationalStore(AppDbContext context)
    {
        if (!context.Database.IsRelational())
            return false;

        var connStr = context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connStr))
            return false;

        return !connStr.Contains(":memory:", StringComparison.OrdinalIgnoreCase)
            && !connStr.Contains("mode=memory", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetStoreKey(AppDbContext context, bool isPersistentRelational)
    {
        if (isPersistentRelational)
            return $"rel:{context.Database.GetConnectionString()}";

        if (context.Database.IsRelational())
            return $"rel-mem:{RuntimeHelpers.GetHashCode(context.Database.GetDbConnection())}";

        return "inmemory";
    }
}
