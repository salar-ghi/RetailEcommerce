namespace Application.Interfaces;

public interface IFinanceService
{
    Task EnsureDefaultsAsync(CancellationToken cancellationToken = default);

    // Branches
    Task<IReadOnlyList<FinanceBranchDto>> GetBranchesAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<FinanceBranchDto> CreateBranchAsync(CreateFinanceBranchDto request, CancellationToken cancellationToken = default);
    Task<FinanceBranchDto?> UpdateBranchAsync(string id, UpdateFinanceBranchDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);

    // Accounts
    Task<IReadOnlyList<FinanceAccountDto>> GetAccountsAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, CancellationToken cancellationToken = default);
    Task<FinanceAccountDto> CreateAccountAsync(CreateFinanceAccountDto request, CancellationToken cancellationToken = default);

    // Chart of Accounts
    Task<IReadOnlyList<ChartOfAccountDto>> GetChartOfAccountsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<ChartOfAccountDto> CreateChartOfAccountAsync(CreateChartOfAccountDto request, CancellationToken cancellationToken = default);

    // Cost Centers
    Task<IReadOnlyList<CostCenterDto>> GetCostCentersAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<CostCenterDto> CreateCostCenterAsync(CreateCostCenterDto request, CancellationToken cancellationToken = default);

    // Journal Entries (Double Entry Bookkeeping)
    Task<PagedResult<JournalEntryDto>> GetJournalEntriesAsync(JournalEntryQueryParams query, CancellationToken cancellationToken = default);
    Task<JournalEntryDto> CreateJournalEntryAsync(CreateJournalEntryDto request, CancellationToken cancellationToken = default);
    Task<JournalEntryDto?> ReverseJournalEntryAsync(string id, string reason, string userId, CancellationToken cancellationToken = default);

    // Accounting Periods
    Task<IReadOnlyList<AccountingPeriodDto>> GetAccountingPeriodsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<AccountingPeriodDto> OpenAccountingPeriodAsync(CreateAccountingPeriodDto request, CancellationToken cancellationToken = default);
    Task<AccountingPeriodDto?> ReopenAccountingPeriodAsync(string id, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<AccountingPeriodDto?> CloseAccountingPeriodAsync(string id, string? userId = null, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<AccountingPeriodDto?> LockAccountingPeriodAsync(string id, string? userId = null, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);

    // Trial Balance
    Task<IReadOnlyList<TrialBalanceItemDto>> GetTrialBalanceAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);

    // Transactions
    Task<IReadOnlyList<FinancialTransactionDto>> GetTransactionsAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, FinancialTransactionStatus? status = null, CancellationToken cancellationToken = default);
    Task<PagedResult<FinancialTransactionDto>> GetTransactionsPagedAsync(TransactionQueryParams query, CancellationToken cancellationToken = default);
    Task<FinancialTransactionDto> CreateTransactionAsync(CreateFinancialTransactionDto request, CancellationToken cancellationToken = default);
    Task<FinancialTransactionDto?> UpdateTransactionAsync(string id, UpdateFinancialTransactionDto request, CancellationToken cancellationToken = default);
    Task<FinancialTransactionDto?> ApproveTransactionAsync(string id, ApprovalDecisionDto request, CancellationToken cancellationToken = default);
    Task<FinancialTransactionDto?> RejectTransactionAsync(string id, ApprovalDecisionDto request, CancellationToken cancellationToken = default);
    Task<FinancialTransactionDto?> ReverseTransactionAsync(string id, string reason, string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FinancialApprovalLogDto>> GetApprovalLogsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);

    // Recurring Bills
    Task<IReadOnlyList<RecurringBillDto>> GetBillsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<RecurringBillDto> CreateBillAsync(CreateRecurringBillDto request, CancellationToken cancellationToken = default);
    Task<RecurringBillDto?> UpdateBillAsync(string id, UpdateRecurringBillDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<RecurringBillDto?> ToggleBillAutoPayAsync(string id, bool autoPay, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<PayBillResultDto> PayBillAsync(string id, PayBillDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);

    // Payroll
    Task<IReadOnlyList<PayrollLineDto>> GetPayrollAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<PayrollLineDto> CreatePayrollEntryAsync(CreatePayrollEntryDto request, CancellationToken cancellationToken = default);
    Task<PayBillResultDto> PayPayrollEntryAsync(string id, PayPayrollEntryDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<RunPayrollCycleResultDto> RunPayrollCycleAsync(RunPayrollCycleDto request, CancellationToken cancellationToken = default);

    // Overview & Reporting
    Task<FinanceOverviewDto> GetOverviewAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CashFlowPointDto>> GetCashFlowAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, int days = 14, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BranchPerformanceDto>> GetBranchPerformanceAsync(string tenantId = FinanceDefaults.TenantId, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);

    // Order Integration
    Task<OnlineStoreFinanceDefaultsDto> ResolveOnlineStoreDefaultsAsync(string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<FinancialTransactionDto> RecordOrderPaymentAsync(RecordOrderFinanceDto request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FinancialTransactionDto>> RecordOrderPaymentsAsync(IEnumerable<RecordOrderFinanceDto> requests, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FinancialTransactionDto>> RecordOrderRefundsAsync(IEnumerable<RecordOrderRefundDto> requests, CancellationToken cancellationToken = default);
    Task<JournalEntryDto?> RecordInventoryCogsAsync(RecordInventoryCogsDto request, CancellationToken cancellationToken = default);
    Task<JournalEntryDto?> RecordInventoryCogsReversalAsync(RecordInventoryCogsDto request, CancellationToken cancellationToken = default);

    // Cash Registers & Cashier Shifts (POS)
    Task<IReadOnlyList<CashRegisterDto>> GetRegistersAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, CancellationToken cancellationToken = default);
    Task<CashRegisterDto> CreateRegisterAsync(CreateCashRegisterDto request, CancellationToken cancellationToken = default);
    Task<CashRegisterDto?> UpdateRegisterAsync(string id, UpdateCashRegisterDto request, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CashierShiftDto>> GetShiftsAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, string? registerId = null, CashierShiftStatus? status = null, CancellationToken cancellationToken = default);
    Task<CashierShiftDto> OpenShiftAsync(OpenCashierShiftDto request, CancellationToken cancellationToken = default);
    Task<CashShiftMovementDto> RecordShiftCashMovementAsync(string shiftId, CashShiftMovementRequestDto request, CancellationToken cancellationToken = default);
    Task<ShiftReportDto?> GetShiftXReportAsync(string shiftId, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);
    Task<ShiftReportDto> CloseShiftAsync(string shiftId, CloseCashierShiftDto request, CancellationToken cancellationToken = default);
    Task<CashierShiftDto?> ReconcileShiftAsync(string shiftId, string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default);

    // Inter-Branch Transfers
    Task<IReadOnlyList<InterBranchTransferResultDto>> GetTransfersAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, CancellationToken cancellationToken = default);
    Task<InterBranchTransferResultDto> CreateInterBranchTransferAsync(CreateInterBranchTransferDto request, CancellationToken cancellationToken = default);

    // Perpetual Inventory Purchase Posting
    Task<InventoryPurchaseResultDto> RecordInventoryPurchaseAsync(RecordInventoryPurchaseDto request, CancellationToken cancellationToken = default);

    // Customer Receivables (AR 1200)
    Task<IReadOnlyList<CustomerReceivableDto>> RecordCustomerCreditsAsync(IEnumerable<RecordCustomerCreditDto> requests, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CustomerReceivableDto>> GetReceivablesAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, string? customerId = null, CustomerReceivableStatus? status = null, bool overdueOnly = false, CancellationToken cancellationToken = default);
    Task<SettleReceivableResultDto> SettleReceivableAsync(string id, SettleReceivableDto request, CancellationToken cancellationToken = default);

    // Supplier Payables (AP 2100)
    Task<IReadOnlyList<SupplierPayableDto>> GetPayablesAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, int? supplierId = null, SupplierPayableStatus? status = null, bool overdueOnly = false, CancellationToken cancellationToken = default);
    Task<PaySupplierPayableResultDto> PaySupplierPayableAsync(string id, PaySupplierPayableDto request, CancellationToken cancellationToken = default);

    // Financial Statements
    Task<IncomeStatementDto> GetIncomeStatementAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? from = null, DateTime? to = null, CancellationToken cancellationToken = default);
    Task<BalanceSheetDto> GetBalanceSheetAsync(string tenantId = FinanceDefaults.TenantId, string? branchId = null, DateTime? asOf = null, CancellationToken cancellationToken = default);
}
