using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Domain.Enums;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastructure.Repositories;

public sealed class FinanceRepository : IFinanceRepository
{
    private static readonly ConcurrentDictionary<string, long> InMemorySequences = new(StringComparer.Ordinal);
    private readonly AppDbContext _context;

    public FinanceRepository(AppDbContext context)
    {
        _context = context;
    }

    public IQueryable<FinanceTenant> FinanceTenants => _context.FinanceTenants.AsNoTracking();
    public IQueryable<FinanceBranch> FinanceBranches => _context.FinanceBranches.AsNoTracking();
    public IQueryable<ChartOfAccount> ChartOfAccounts => _context.ChartOfAccounts.AsNoTracking();
    public IQueryable<FinanceAccount> FinanceAccounts => _context.FinanceAccounts.AsNoTracking();
    public IQueryable<FinancialTransaction> FinancialTransactions => _context.FinancialTransactions.AsNoTracking();
    public IQueryable<FinancialApprovalLog> FinancialApprovalLogs => _context.FinancialApprovalLogs.AsNoTracking();
    public IQueryable<FinancialAuditLog> FinancialAuditLogs => _context.FinancialAuditLogs.AsNoTracking();
    public IQueryable<RecurringFinancialObligation> RecurringFinancialObligations => _context.RecurringFinancialObligations.AsNoTracking();
    public IQueryable<PayrollRun> PayrollRuns => _context.PayrollRuns.AsNoTracking();
    public IQueryable<PayrollLine> PayrollLines => _context.PayrollLines.AsNoTracking();
    public IQueryable<JournalEntry> JournalEntries => _context.JournalEntries.AsNoTracking();
    public IQueryable<JournalEntryLine> JournalEntryLines => _context.JournalEntryLines.AsNoTracking();
    public IQueryable<CostCenter> CostCenters => _context.CostCenters.AsNoTracking();
    public IQueryable<AccountingPeriod> AccountingPeriods => _context.AccountingPeriods.AsNoTracking();
    public IQueryable<CashRegister> CashRegisters => _context.CashRegisters.AsNoTracking();
    public IQueryable<CashierShift> CashierShifts => _context.CashierShifts.AsNoTracking();
    public IQueryable<CashShiftMovement> CashShiftMovements => _context.CashShiftMovements.AsNoTracking();
    public IQueryable<CustomerReceivable> CustomerReceivables => _context.CustomerReceivables.AsNoTracking();
    public IQueryable<SupplierPayable> SupplierPayables => _context.SupplierPayables.AsNoTracking();

    public async Task AddTenantAsync(FinanceTenant tenant, CancellationToken cancellationToken = default) =>
        await _context.FinanceTenants.AddAsync(tenant, cancellationToken);

    public async Task AddBranchAsync(FinanceBranch branch, CancellationToken cancellationToken = default) =>
        await _context.FinanceBranches.AddAsync(branch, cancellationToken);

    public async Task AddChartOfAccountAsync(ChartOfAccount account, CancellationToken cancellationToken = default) =>
        await _context.ChartOfAccounts.AddAsync(account, cancellationToken);

    public async Task AddChartOfAccountsAsync(IEnumerable<ChartOfAccount> accounts, CancellationToken cancellationToken = default) =>
        await _context.ChartOfAccounts.AddRangeAsync(accounts, cancellationToken);

    public async Task AddFinanceAccountAsync(FinanceAccount account, CancellationToken cancellationToken = default) =>
        await _context.FinanceAccounts.AddAsync(account, cancellationToken);

    public async Task AddTransactionAsync(FinancialTransaction transaction, CancellationToken cancellationToken = default) =>
        await _context.FinancialTransactions.AddAsync(transaction, cancellationToken);

    public async Task AddJournalEntryAsync(JournalEntry journalEntry, CancellationToken cancellationToken = default) =>
        await _context.JournalEntries.AddAsync(journalEntry, cancellationToken);

    public async Task AddApprovalLogAsync(FinancialApprovalLog approvalLog, CancellationToken cancellationToken = default) =>
        await _context.FinancialApprovalLogs.AddAsync(approvalLog, cancellationToken);

    public async Task AddAuditLogAsync(FinancialAuditLog auditLog, CancellationToken cancellationToken = default) =>
        await _context.FinancialAuditLogs.AddAsync(auditLog, cancellationToken);

    public async Task AddAccountingPeriodAsync(AccountingPeriod period, CancellationToken cancellationToken = default) =>
        await _context.AccountingPeriods.AddAsync(period, cancellationToken);

    public async Task AddCostCenterAsync(CostCenter costCenter, CancellationToken cancellationToken = default) =>
        await _context.CostCenters.AddAsync(costCenter, cancellationToken);

    public async Task AddBillAsync(RecurringFinancialObligation bill, CancellationToken cancellationToken = default) =>
        await _context.RecurringFinancialObligations.AddAsync(bill, cancellationToken);

    public async Task AddPayrollRunAsync(PayrollRun run, CancellationToken cancellationToken = default) =>
        await _context.PayrollRuns.AddAsync(run, cancellationToken);

    public async Task AddPayrollLineAsync(PayrollLine line, CancellationToken cancellationToken = default) =>
        await _context.PayrollLines.AddAsync(line, cancellationToken);

    public async Task AddCashRegisterAsync(CashRegister register, CancellationToken cancellationToken = default) =>
        await _context.CashRegisters.AddAsync(register, cancellationToken);

    public async Task AddCashierShiftAsync(CashierShift shift, CancellationToken cancellationToken = default) =>
        await _context.CashierShifts.AddAsync(shift, cancellationToken);

    public async Task AddCashShiftMovementAsync(CashShiftMovement movement, CancellationToken cancellationToken = default) =>
        await _context.CashShiftMovements.AddAsync(movement, cancellationToken);

    public async Task AddCustomerReceivableAsync(CustomerReceivable receivable, CancellationToken cancellationToken = default) =>
        await _context.CustomerReceivables.AddAsync(receivable, cancellationToken);

    public async Task AddSupplierPayableAsync(SupplierPayable payable, CancellationToken cancellationToken = default) =>
        await _context.SupplierPayables.AddAsync(payable, cancellationToken);

    public async Task<FinancialTransaction?> GetTransactionForUpdateAsync(string id, CancellationToken cancellationToken = default) =>
        await _context.FinancialTransactions.AsTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);

    public async Task<JournalEntry?> GetJournalEntryForUpdateAsync(string id, CancellationToken cancellationToken = default) =>
        await _context.JournalEntries
            .AsTracking()
            .Include(x => x.Lines.Where(l => !l.IsDeleted))
            .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);

    public async Task<AccountingPeriod?> GetAccountingPeriodForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.AccountingPeriods.AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<FinanceAccount?> GetFinanceAccountForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.FinanceAccounts.AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<FinanceBranch?> GetBranchForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.FinanceBranches.AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<RecurringFinancialObligation?> GetBillForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.RecurringFinancialObligations.AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<PayrollLine?> GetPayrollLineForUpdateAsync(string id, CancellationToken cancellationToken = default) =>
        await _context.PayrollLines.AsTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);

    public async Task<PayrollRun?> GetPayrollRunForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.PayrollRuns.AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<CashRegister?> GetCashRegisterForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.CashRegisters.AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<CashierShift?> GetCashierShiftForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.CashierShifts
            .AsTracking()
            .Include(x => x.Register)
            .Include(x => x.Branch)
            .Include(x => x.Movements.Where(m => !m.IsDeleted))
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<CustomerReceivable?> GetCustomerReceivableForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.CustomerReceivables
            .AsTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<SupplierPayable?> GetSupplierPayableForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default) =>
        await _context.SupplierPayables
            .AsTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId && !x.IsDeleted, cancellationToken);

    public async Task<long> GetNextSequenceValueAsync(string tenantId, string sequenceType, DateTime dateUtc, CancellationToken cancellationToken = default)
    {
        var normalizedTenantId = string.IsNullOrWhiteSpace(tenantId) ? "default-tenant" : tenantId.Trim();
        var normalizedType = sequenceType.Trim().ToUpperInvariant();
        var periodKey = (dateUtc.Year * 10000) + (dateUtc.Month * 100) + dateUtc.Day;

        if (!_context.Database.IsRelational())
        {
            var storeKey = GetInMemoryStoreKey();
            var key = $"{storeKey}|{normalizedTenantId}|{normalizedType}|{periodKey}";
            return InMemorySequences.AddOrUpdate(key, 1L, (_, current) => current + 1L);
        }

        if (_context.Database.IsSqlServer())
        {
            return await ExecuteSequenceScalarAsync(
                """
                SET NOCOUNT ON;
                MERGE [FinanceNumberSequences] WITH (HOLDLOCK) AS target
                USING (SELECT @tenantId AS TenantId, @sequenceType AS SequenceType, @periodKey AS PeriodKey) AS source
                ON target.[TenantId] = source.[TenantId]
                   AND target.[SequenceType] = source.[SequenceType]
                   AND target.[PeriodKey] = source.[PeriodKey]
                WHEN MATCHED THEN
                    UPDATE SET [LastValue] = target.[LastValue] + 1,
                               [UpdatedOn] = SYSUTCDATETIME()
                WHEN NOT MATCHED THEN
                    INSERT ([TenantId], [SequenceType], [PeriodKey], [LastValue], [UpdatedOn])
                    VALUES (source.[TenantId], source.[SequenceType], source.[PeriodKey], 1, SYSUTCDATETIME())
                OUTPUT inserted.[LastValue];
                """,
                normalizedTenantId,
                normalizedType,
                periodKey,
                includeUtcNowParam: false,
                cancellationToken);
        }

        return await ExecuteSequenceScalarAsync(
            """
            INSERT INTO "FinanceNumberSequences" ("TenantId", "SequenceType", "PeriodKey", "LastValue", "UpdatedOn", "RowVersion")
            VALUES (@tenantId, @sequenceType, @periodKey, 1, @now, X'01')
            ON CONFLICT ("TenantId", "SequenceType", "PeriodKey")
            DO UPDATE SET "LastValue" = "LastValue" + 1, "UpdatedOn" = @now
            RETURNING "LastValue";
            """,
            normalizedTenantId,
            normalizedType,
            periodKey,
            includeUtcNowParam: true,
            cancellationToken);
    }

    public async Task SaveChangesWithAccountBalanceRetryAsync(CancellationToken cancellationToken = default, int maxRetries = 10)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException ex) when (attempt < maxRetries)
            {
                var financeAccountEntries = ex.Entries
                    .Where(e => e.Entity is FinanceAccount)
                    .ToList();

                if (financeAccountEntries.Count == 0 || financeAccountEntries.Count != ex.Entries.Count)
                {
                    throw;
                }

                foreach (var entry in financeAccountEntries)
                {
                    var originalBalance = (decimal)entry.Property(nameof(FinanceAccount.CurrentBalance)).OriginalValue!;
                    var proposedBalance = (decimal)entry.Property(nameof(FinanceAccount.CurrentBalance)).CurrentValue!;
                    var delta = proposedBalance - originalBalance;

                    var databaseValues = await entry.GetDatabaseValuesAsync(cancellationToken);
                    if (databaseValues is null)
                    {
                        throw;
                    }

                    var account = (FinanceAccount)entry.Entity;
                    var freshBalance = (decimal)databaseValues[nameof(FinanceAccount.CurrentBalance)]!;
                    var scale = account.Currency is FinanceCurrency.IRR or FinanceCurrency.IRT ? 0 : 2;
                    account.CurrentBalance = decimal.Round(freshBalance + delta, scale, MidpointRounding.AwayFromZero);
                    account.ModifiedTime = DateTime.UtcNow;

                    entry.OriginalValues.SetValues(databaseValues);
                    entry.Property(nameof(FinanceAccount.CurrentBalance)).IsModified = true;
                    entry.Property(nameof(FinanceAccount.ModifiedTime)).IsModified = true;
                    entry.Property(nameof(FinanceAccount.RowVersion)).IsModified = false;
                }

                await Task.Delay(5 * (attempt + 1) + Random.Shared.Next(1, 15), cancellationToken);
            }
        }
    }

    private async Task<long> ExecuteSequenceScalarAsync(
        string sql,
        string tenantId,
        string sequenceType,
        int periodKey,
        bool includeUtcNowParam,
        CancellationToken cancellationToken)
    {
        var connection = _context.Database.GetDbConnection();
        var shouldClose = false;
        if (connection.State != ConnectionState.Open)
        {
            await _context.Database.OpenConnectionAsync(cancellationToken);
            shouldClose = _context.Database.CurrentTransaction is null;
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Transaction = _context.Database.CurrentTransaction?.GetDbTransaction();

            AddParameter(command, "@tenantId", tenantId);
            AddParameter(command, "@sequenceType", sequenceType);
            AddParameter(command, "@periodKey", periodKey);
            if (includeUtcNowParam)
            {
                AddParameter(command, "@now", DateTime.UtcNow.ToString("o"));
            }

            var scalar = await command.ExecuteScalarAsync(cancellationToken);
            return Convert.ToInt64(scalar);
        }
        finally
        {
            if (shouldClose)
            {
                await _context.Database.CloseConnectionAsync();
            }
        }
    }

    private static void AddParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private string GetInMemoryStoreKey()
    {
        var options = _context.GetService<IDbContextOptions>();
        var inMemoryExt = options.Extensions.FirstOrDefault(e =>
            string.Equals(e.GetType().Name, "InMemoryOptionsExtension", StringComparison.Ordinal));
        var storeName = inMemoryExt?.GetType().GetProperty("StoreName")?.GetValue(inMemoryExt) as string;
        return string.IsNullOrWhiteSpace(storeName) ? "inmemory" : storeName;
    }

    public Task EnsureDefaultsSeededAsync(string tenantId = "default-tenant", bool forceVerify = false, CancellationToken cancellationToken = default) =>
        FinanceDefaultsSeeder.EnsureDefaultsAsync(_context, tenantId, forceVerify, cancellationToken);
}
