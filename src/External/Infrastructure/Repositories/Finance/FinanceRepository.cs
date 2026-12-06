using Infrastructure.Persistence;

namespace Infrastructure.Repositories;

public sealed class FinanceRepository : IFinanceRepository
{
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
    public IQueryable<RecurringFinancialObligation> RecurringFinancialObligations => _context.RecurringFinancialObligations.AsNoTracking();
    public IQueryable<PayrollRun> PayrollRuns => _context.PayrollRuns.AsNoTracking();
    public IQueryable<PayrollLine> PayrollLines => _context.PayrollLines.AsNoTracking();
    public IQueryable<JournalEntry> JournalEntries => _context.JournalEntries.AsNoTracking();
    public IQueryable<JournalEntryLine> JournalEntryLines => _context.JournalEntryLines.AsNoTracking();
    public IQueryable<CostCenter> CostCenters => _context.CostCenters.AsNoTracking();
    public IQueryable<AccountingPeriod> AccountingPeriods => _context.AccountingPeriods.AsNoTracking();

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

    public async Task AddCostCenterAsync(CostCenter costCenter, CancellationToken cancellationToken = default) =>
        await _context.CostCenters.AddAsync(costCenter, cancellationToken);

    public async Task AddBillAsync(RecurringFinancialObligation bill, CancellationToken cancellationToken = default) =>
        await _context.RecurringFinancialObligations.AddAsync(bill, cancellationToken);

    public async Task AddPayrollRunAsync(PayrollRun run, CancellationToken cancellationToken = default) =>
        await _context.PayrollRuns.AddAsync(run, cancellationToken);

    public async Task AddPayrollLineAsync(PayrollLine line, CancellationToken cancellationToken = default) =>
        await _context.PayrollLines.AddAsync(line, cancellationToken);

    public async Task<FinancialTransaction?> GetTransactionForUpdateAsync(string id, CancellationToken cancellationToken = default) =>
        await _context.FinancialTransactions.AsTracking().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, cancellationToken);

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

    public Task EnsureDefaultsSeededAsync(string tenantId = "default-tenant", bool forceVerify = false, CancellationToken cancellationToken = default) =>
        FinanceDefaultsSeeder.EnsureDefaultsAsync(_context, tenantId, forceVerify, cancellationToken);
}
