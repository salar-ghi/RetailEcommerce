namespace Domain.IRepositories;

public interface IFinanceRepository
{
    IQueryable<FinanceTenant> FinanceTenants { get; }
    IQueryable<FinanceBranch> FinanceBranches { get; }
    IQueryable<ChartOfAccount> ChartOfAccounts { get; }
    IQueryable<FinanceAccount> FinanceAccounts { get; }
    IQueryable<FinancialTransaction> FinancialTransactions { get; }
    IQueryable<FinancialApprovalLog> FinancialApprovalLogs { get; }
    IQueryable<FinancialAuditLog> FinancialAuditLogs { get; }
    IQueryable<RecurringFinancialObligation> RecurringFinancialObligations { get; }
    IQueryable<PayrollRun> PayrollRuns { get; }
    IQueryable<PayrollLine> PayrollLines { get; }
    IQueryable<JournalEntry> JournalEntries { get; }
    IQueryable<JournalEntryLine> JournalEntryLines { get; }
    IQueryable<CostCenter> CostCenters { get; }
    IQueryable<AccountingPeriod> AccountingPeriods { get; }
    IQueryable<CashRegister> CashRegisters { get; }
    IQueryable<CashierShift> CashierShifts { get; }
    IQueryable<CashShiftMovement> CashShiftMovements { get; }
    IQueryable<CustomerReceivable> CustomerReceivables { get; }
    IQueryable<SupplierPayable> SupplierPayables { get; }

    Task AddTenantAsync(FinanceTenant tenant, CancellationToken cancellationToken = default);
    Task AddBranchAsync(FinanceBranch branch, CancellationToken cancellationToken = default);
    Task AddChartOfAccountAsync(ChartOfAccount account, CancellationToken cancellationToken = default);
    Task AddChartOfAccountsAsync(IEnumerable<ChartOfAccount> accounts, CancellationToken cancellationToken = default);
    Task AddFinanceAccountAsync(FinanceAccount account, CancellationToken cancellationToken = default);
    Task AddTransactionAsync(FinancialTransaction transaction, CancellationToken cancellationToken = default);
    Task AddJournalEntryAsync(JournalEntry journalEntry, CancellationToken cancellationToken = default);
    Task AddApprovalLogAsync(FinancialApprovalLog approvalLog, CancellationToken cancellationToken = default);
    Task AddAuditLogAsync(FinancialAuditLog auditLog, CancellationToken cancellationToken = default);
    Task AddAccountingPeriodAsync(AccountingPeriod period, CancellationToken cancellationToken = default);
    Task AddCostCenterAsync(CostCenter costCenter, CancellationToken cancellationToken = default);
    Task AddBillAsync(RecurringFinancialObligation bill, CancellationToken cancellationToken = default);
    Task AddPayrollRunAsync(PayrollRun run, CancellationToken cancellationToken = default);
    Task AddPayrollLineAsync(PayrollLine line, CancellationToken cancellationToken = default);
    Task AddCashRegisterAsync(CashRegister register, CancellationToken cancellationToken = default);
    Task AddCashierShiftAsync(CashierShift shift, CancellationToken cancellationToken = default);
    Task AddCashShiftMovementAsync(CashShiftMovement movement, CancellationToken cancellationToken = default);
    Task AddCustomerReceivableAsync(CustomerReceivable receivable, CancellationToken cancellationToken = default);
    Task AddSupplierPayableAsync(SupplierPayable payable, CancellationToken cancellationToken = default);

    Task<FinancialTransaction?> GetTransactionForUpdateAsync(string id, CancellationToken cancellationToken = default);
    Task<JournalEntry?> GetJournalEntryForUpdateAsync(string id, CancellationToken cancellationToken = default);
    Task<AccountingPeriod?> GetAccountingPeriodForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<FinanceAccount?> GetFinanceAccountForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<FinanceBranch?> GetBranchForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<RecurringFinancialObligation?> GetBillForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<PayrollLine?> GetPayrollLineForUpdateAsync(string id, CancellationToken cancellationToken = default);
    Task<PayrollRun?> GetPayrollRunForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<CashRegister?> GetCashRegisterForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<CashierShift?> GetCashierShiftForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<CustomerReceivable?> GetCustomerReceivableForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<SupplierPayable?> GetSupplierPayableForUpdateAsync(string id, string tenantId, CancellationToken cancellationToken = default);
    Task<long> GetNextSequenceValueAsync(string tenantId, string sequenceType, DateTime dateUtc, CancellationToken cancellationToken = default);
    Task SaveChangesWithAccountBalanceRetryAsync(CancellationToken cancellationToken = default, int maxRetries = 10);
    Task EnsureDefaultsSeededAsync(string tenantId = "default-tenant", bool forceVerify = false, CancellationToken cancellationToken = default);
}
