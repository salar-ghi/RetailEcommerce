using Microsoft.AspNetCore.Authorization;
using Presentation.Helpers;

namespace Presentation.Controllers;

[ApiController]
[Route("api/finance")]
[Authorize]
public sealed class FinanceController : ControllerBase
{
    private readonly IFinanceService _financeService;
    private readonly ICurrentUserService _currentUserService;

    public FinanceController(IFinanceService financeService, ICurrentUserService currentUserService)
    {
        _financeService = financeService;
        _currentUserService = currentUserService;
    }

    [HttpPost("ensure-defaults")]
    [RequirePermission(PermissionCatalog.FinanceOverviewWrite, PermissionCatalog.FinanceBranchesWrite)]
    public async Task<IActionResult> EnsureDefaults(CancellationToken cancellationToken)
    {
        await _financeService.EnsureDefaultsAsync(cancellationToken);
        return NoContent();
    }

    // Branches
    [HttpGet("branches")]
    [RequirePermission(PermissionCatalog.FinanceBranchesRead, PermissionCatalog.FinanceOverviewRead)]
    public async Task<ActionResult<IReadOnlyList<FinanceBranchDto>>> GetBranches([FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetBranchesAsync(tenantId, cancellationToken));

    [HttpPost("branches")]
    [RequirePermission(PermissionCatalog.FinanceBranchesWrite)]
    public async Task<ActionResult<FinanceBranchDto>> CreateBranch([FromBody] CreateFinanceBranchDto request, CancellationToken cancellationToken)
    {
        var branch = await _financeService.CreateBranchAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetBranches), new { tenantId = branch.TenantId }, branch);
    }

    [HttpPut("branches/{id}")]
    [RequirePermission(PermissionCatalog.FinanceBranchesUpdate, PermissionCatalog.FinanceBranchesWrite)]
    public async Task<ActionResult<FinanceBranchDto>> UpdateBranch(string id, [FromBody] UpdateFinanceBranchDto request, [FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var branch = await _financeService.UpdateBranchAsync(id, request, tenantId, cancellationToken);
        return branch is null ? NotFound() : Ok(branch);
    }

    // Accounts
    [HttpGet("accounts")]
    [RequirePermission(PermissionCatalog.FinanceOverviewRead, PermissionCatalog.FinanceTransactionsRead, PermissionCatalog.FinanceBranchesRead)]
    public async Task<ActionResult<IReadOnlyList<FinanceAccountDto>>> GetAccounts([FromQuery] string tenantId = FinanceDefaults.TenantId, [FromQuery] string? branchId = null, CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetAccountsAsync(tenantId, branchId, cancellationToken));

    [HttpPost("accounts")]
    [RequirePermission(PermissionCatalog.FinanceBranchesWrite, PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<FinanceAccountDto>> CreateAccount([FromBody] CreateFinanceAccountDto request, CancellationToken cancellationToken)
    {
        var account = await _financeService.CreateAccountAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetAccounts), new { tenantId = account.TenantId }, account);
    }

    // Chart of Accounts
    [HttpGet("chart-of-accounts")]
    [RequirePermission(PermissionCatalog.FinanceOverviewRead, PermissionCatalog.FinanceTransactionsRead, PermissionCatalog.FinanceReportsRead)]
    public async Task<ActionResult<IReadOnlyList<ChartOfAccountDto>>> GetChartOfAccounts([FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetChartOfAccountsAsync(tenantId, cancellationToken));

    [HttpPost("chart-of-accounts")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite, PermissionCatalog.FinanceBranchesWrite)]
    public async Task<ActionResult<ChartOfAccountDto>> CreateChartOfAccount([FromBody] CreateChartOfAccountDto request, CancellationToken cancellationToken)
    {
        var coa = await _financeService.CreateChartOfAccountAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetChartOfAccounts), new { tenantId = coa.TenantId }, coa);
    }

    // Cost Centers
    [HttpGet("cost-centers")]
    [RequirePermission(PermissionCatalog.FinanceOverviewRead, PermissionCatalog.FinanceTransactionsRead, PermissionCatalog.FinanceBranchesRead)]
    public async Task<ActionResult<IReadOnlyList<CostCenterDto>>> GetCostCenters([FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetCostCentersAsync(tenantId, cancellationToken));

    [HttpPost("cost-centers")]
    [RequirePermission(PermissionCatalog.FinanceBranchesWrite, PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<CostCenterDto>> CreateCostCenter([FromBody] CreateCostCenterDto request, CancellationToken cancellationToken)
    {
        var cc = await _financeService.CreateCostCenterAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetCostCenters), new { tenantId = cc.TenantId }, cc);
    }

    // Journal Entries (Double Entry Bookkeeping)
    [HttpGet("journal-entries")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsRead, PermissionCatalog.FinanceReportsRead)]
    public async Task<ActionResult<PagedResult<JournalEntryDto>>> GetJournalEntries([FromQuery] JournalEntryQueryParams query, CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetJournalEntriesAsync(query, cancellationToken));

    [HttpPost("journal-entries")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<JournalEntryDto>> CreateJournalEntry([FromBody] CreateJournalEntryDto request, CancellationToken cancellationToken)
    {
        var entry = await _financeService.CreateJournalEntryAsync(request, cancellationToken);
        return Ok(entry);
    }

    [HttpPost("journal-entries/{id}/reverse")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsUpdate, PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<JournalEntryDto>> ReverseJournalEntry(string id, [FromBody] ReverseFinanceRequestDto request, CancellationToken cancellationToken)
    {
        var userId = string.IsNullOrWhiteSpace(request.UserId) ? _currentUserService.UserId : request.UserId;
        var entry = await _financeService.ReverseJournalEntryAsync(id, request.Reason, userId, cancellationToken);
        return entry is null ? NotFound() : Ok(entry);
    }

    // Accounting Periods
    [HttpGet("periods")]
    [RequirePermission(PermissionCatalog.FinanceOverviewRead, PermissionCatalog.FinanceReportsRead, PermissionCatalog.FinanceTransactionsRead)]
    public async Task<ActionResult<IReadOnlyList<AccountingPeriodDto>>> GetAccountingPeriods(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetAccountingPeriodsAsync(tenantId, cancellationToken));

    [HttpPost("periods")]
    [RequirePermission(PermissionCatalog.FinanceApprovalsWrite, PermissionCatalog.FinanceApprovalsUpdate)]
    public async Task<ActionResult<AccountingPeriodDto>> OpenAccountingPeriod(
        [FromBody] CreateAccountingPeriodDto request,
        CancellationToken cancellationToken = default)
    {
        var period = await _financeService.OpenAccountingPeriodAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetAccountingPeriods), new { tenantId = period.TenantId }, period);
    }

    [HttpPost("periods/{id}/open")]
    [RequirePermission(PermissionCatalog.FinanceApprovalsUpdate)]
    public async Task<ActionResult<AccountingPeriodDto>> ReopenAccountingPeriod(
        string id,
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        CancellationToken cancellationToken = default)
    {
        var period = await _financeService.ReopenAccountingPeriodAsync(id, tenantId, cancellationToken);
        return period is null ? NotFound() : Ok(period);
    }

    [HttpPost("periods/{id}/close")]
    [RequirePermission(PermissionCatalog.FinanceApprovalsUpdate)]
    public async Task<ActionResult<AccountingPeriodDto>> CloseAccountingPeriod(
        string id,
        [FromBody] AccountingPeriodActionDto? request = null,
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        CancellationToken cancellationToken = default)
    {
        var userId = string.IsNullOrWhiteSpace(request?.UserId) ? _currentUserService.UserId : request.UserId;
        var period = await _financeService.CloseAccountingPeriodAsync(id, userId, tenantId, cancellationToken);
        return period is null ? NotFound() : Ok(period);
    }

    [HttpPost("periods/{id}/lock")]
    [RequirePermission(PermissionCatalog.FinanceApprovalsUpdate)]
    public async Task<ActionResult<AccountingPeriodDto>> LockAccountingPeriod(
        string id,
        [FromBody] AccountingPeriodActionDto? request = null,
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        CancellationToken cancellationToken = default)
    {
        var userId = string.IsNullOrWhiteSpace(request?.UserId) ? _currentUserService.UserId : request.UserId;
        var period = await _financeService.LockAccountingPeriodAsync(id, userId, tenantId, cancellationToken);
        return period is null ? NotFound() : Ok(period);
    }

    // Trial Balance
    [HttpGet("trial-balance")]
    [RequirePermission(PermissionCatalog.FinanceReportsRead, PermissionCatalog.FinanceTransactionsRead)]
    public async Task<ActionResult<IReadOnlyList<TrialBalanceItemDto>>> GetTrialBalance(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetTrialBalanceAsync(tenantId, branchId, from, to, cancellationToken));

    // Transactions
    [HttpGet("transactions")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsRead)]
    public async Task<IActionResult> GetTransactions(
        [FromQuery] TransactionQueryParams query,
        CancellationToken cancellationToken = default)
    {
        if (query.PageIndex.HasValue || query.PageSize.HasValue || !string.IsNullOrWhiteSpace(query.Search) || !string.IsNullOrWhiteSpace(query.SortBy))
        {
            return Ok(await _financeService.GetTransactionsPagedAsync(query, cancellationToken));
        }

        FinancialTransactionStatus? status = null;
        if (!string.IsNullOrWhiteSpace(query.Status) && Enum.TryParse<FinancialTransactionStatus>(query.Status, true, out var parsedStatus))
        {
            status = parsedStatus;
        }

        var list = await _financeService.GetTransactionsAsync(query.TenantId, query.BranchId, status, cancellationToken);
        return Ok(list);
    }

    [HttpPost("transactions")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<FinancialTransactionDto>> CreateTransaction([FromBody] CreateFinancialTransactionDto request, CancellationToken cancellationToken)
    {
        var transaction = await _financeService.CreateTransactionAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetTransactions), new { tenantId = transaction.TenantId }, transaction);
    }

    [HttpPut("transactions/{id}")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsUpdate, PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<FinancialTransactionDto>> UpdateTransaction(string id, [FromBody] UpdateFinancialTransactionDto request, CancellationToken cancellationToken)
    {
        var transaction = await _financeService.UpdateTransactionAsync(id, request, cancellationToken);
        return transaction is null ? NotFound() : Ok(transaction);
    }

    [HttpPost("transactions/{id}/approve")]
    [RequirePermission(PermissionCatalog.FinanceApprovalsUpdate, PermissionCatalog.FinanceApprovalsWrite)]
    public async Task<ActionResult<FinancialTransactionDto>> ApproveTransaction(string id, [FromBody] ApprovalDecisionDto request, CancellationToken cancellationToken)
    {
        var transaction = await _financeService.ApproveTransactionAsync(id, request, cancellationToken);
        return transaction is null ? NotFound() : Ok(transaction);
    }

    [HttpPost("transactions/{id}/reject")]
    [RequirePermission(PermissionCatalog.FinanceApprovalsUpdate, PermissionCatalog.FinanceApprovalsWrite)]
    public async Task<ActionResult<FinancialTransactionDto>> RejectTransaction(string id, [FromBody] ApprovalDecisionDto request, CancellationToken cancellationToken)
    {
        var transaction = await _financeService.RejectTransactionAsync(id, request, cancellationToken);
        return transaction is null ? NotFound() : Ok(transaction);
    }

    [HttpPost("transactions/{id}/reverse")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsUpdate, PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<FinancialTransactionDto>> ReverseTransaction(string id, [FromBody] ReverseFinanceRequestDto request, CancellationToken cancellationToken)
    {
        var userId = string.IsNullOrWhiteSpace(request.UserId) ? _currentUserService.UserId : request.UserId;
        var transaction = await _financeService.ReverseTransactionAsync(id, request.Reason, userId, cancellationToken);
        return transaction is null ? NotFound() : Ok(transaction);
    }

    [HttpGet("approval-logs")]
    [HttpGet("approvals/logs")]
    [RequirePermission(PermissionCatalog.FinanceApprovalsRead)]
    public async Task<ActionResult<IReadOnlyList<FinancialApprovalLogDto>>> GetApprovalLogs([FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetApprovalLogsAsync(tenantId, cancellationToken));

    // Recurring Bills
    [HttpGet("bills")]
    [RequirePermission(PermissionCatalog.FinanceBillsRead)]
    public async Task<ActionResult<IReadOnlyList<RecurringBillDto>>> GetBills([FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetBillsAsync(tenantId, cancellationToken));

    [HttpPost("bills")]
    [RequirePermission(PermissionCatalog.FinanceBillsWrite)]
    public async Task<ActionResult<RecurringBillDto>> CreateBill([FromBody] CreateRecurringBillDto request, CancellationToken cancellationToken)
    {
        var bill = await _financeService.CreateBillAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetBills), new { tenantId = bill.TenantId }, bill);
    }

    [HttpPut("bills/{id}")]
    [RequirePermission(PermissionCatalog.FinanceBillsUpdate, PermissionCatalog.FinanceBillsWrite)]
    public async Task<ActionResult<RecurringBillDto>> UpdateBill(string id, [FromBody] UpdateRecurringBillDto request, [FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var bill = await _financeService.UpdateBillAsync(id, request, tenantId, cancellationToken);
        return bill is null ? NotFound() : Ok(bill);
    }

    [HttpPatch("bills/{id}/auto-pay")]
    [RequirePermission(PermissionCatalog.FinanceBillsUpdate, PermissionCatalog.FinanceBillsWrite)]
    public async Task<ActionResult<RecurringBillDto>> ToggleBillAutoPay(string id, [FromBody] ToggleBillAutoPayDto request, [FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var bill = await _financeService.ToggleBillAutoPayAsync(id, request.AutoPay, tenantId, cancellationToken);
        return bill is null ? NotFound() : Ok(bill);
    }

    [HttpPost("bills/{id}/pay")]
    [RequirePermission(PermissionCatalog.FinanceBillsWrite)]
    public async Task<ActionResult<PayBillResultDto>> PayBill(string id, [FromBody] PayBillDto request, [FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var result = await _financeService.PayBillAsync(id, request, tenantId, cancellationToken);
        return Ok(result);
    }

    // Payroll
    [HttpGet("payroll")]
    [RequirePermission(PermissionCatalog.FinancePayrollRead)]
    public async Task<ActionResult<IReadOnlyList<PayrollLineDto>>> GetPayroll([FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetPayrollAsync(tenantId, cancellationToken));

    [HttpPost("payroll")]
    [RequirePermission(PermissionCatalog.FinancePayrollWrite)]
    public async Task<ActionResult<PayrollLineDto>> CreatePayrollEntry([FromBody] CreatePayrollEntryDto request, CancellationToken cancellationToken)
    {
        var entry = await _financeService.CreatePayrollEntryAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetPayroll), new { tenantId = entry.EmployeeId }, entry);
    }

    [HttpPost("payroll/{id}/pay")]
    [RequirePermission(PermissionCatalog.FinancePayrollWrite)]
    public async Task<ActionResult<PayBillResultDto>> PayPayrollEntry(string id, [FromBody] PayPayrollEntryDto request, [FromQuery] string tenantId = FinanceDefaults.TenantId, CancellationToken cancellationToken = default)
    {
        var result = await _financeService.PayPayrollEntryAsync(id, request, tenantId, cancellationToken);
        return Ok(result);
    }

    [HttpPost("payroll/run-cycle")]
    [RequirePermission(PermissionCatalog.FinancePayrollWrite)]
    public async Task<ActionResult<RunPayrollCycleResultDto>> RunPayrollCycle([FromBody] RunPayrollCycleDto request, CancellationToken cancellationToken)
    {
        var result = await _financeService.RunPayrollCycleAsync(request, cancellationToken);
        return Ok(result);
    }

    // Summary & Reports
    [HttpGet("overview")]
    [HttpGet("summary")]
    [RequirePermission(PermissionCatalog.FinanceOverviewRead)]
    public async Task<ActionResult<FinanceOverviewDto>> GetOverview(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetOverviewAsync(tenantId, branchId, from, to, cancellationToken));

    [HttpGet("reports/cash-flow")]
    [HttpGet("cashflow")]
    [RequirePermission(PermissionCatalog.FinanceReportsRead, PermissionCatalog.FinanceOverviewRead)]
    public async Task<ActionResult<IReadOnlyList<CashFlowPointDto>>> GetCashFlow(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        [FromQuery] int days = 14,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetCashFlowAsync(tenantId, branchId, from, to, days, cancellationToken));

    [HttpGet("reports/branch-performance")]
    [HttpGet("branch-performance")]
    [RequirePermission(PermissionCatalog.FinanceReportsRead, PermissionCatalog.FinanceOverviewRead)]
    public async Task<ActionResult<IReadOnlyList<BranchPerformanceDto>>> GetBranchPerformance(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetBranchPerformanceAsync(tenantId, from, to, cancellationToken));

    [HttpPost("source-documents/orders/post-payment")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<FinancialTransactionDto>> RecordOrderPayment([FromBody] RecordOrderFinanceDto request, CancellationToken cancellationToken)
        => Ok(await _financeService.RecordOrderPaymentAsync(request, cancellationToken));

    [HttpPost("source-documents/orders/post-refund")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<IReadOnlyList<FinancialTransactionDto>>> RecordOrderRefund([FromBody] RecordOrderRefundDto request, CancellationToken cancellationToken)
        => Ok(await _financeService.RecordOrderRefundsAsync(new[] { request }, cancellationToken));

    // Cash Registers & Cashier Shifts (POS)
    [HttpGet("registers")]
    [RequirePermission(PermissionCatalog.FinanceBranchesRead, PermissionCatalog.FinanceTransactionsRead)]
    public async Task<ActionResult<IReadOnlyList<CashRegisterDto>>> GetRegisters(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetRegistersAsync(tenantId, branchId, cancellationToken));

    [HttpPost("registers")]
    [RequirePermission(PermissionCatalog.FinanceBranchesWrite)]
    public async Task<ActionResult<CashRegisterDto>> CreateRegister(
        [FromBody] CreateCashRegisterDto request,
        CancellationToken cancellationToken = default)
    {
        var register = await _financeService.CreateRegisterAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetRegisters), new { tenantId = register.TenantId, branchId = register.BranchId }, register);
    }

    [HttpPut("registers/{id}")]
    [RequirePermission(PermissionCatalog.FinanceBranchesUpdate, PermissionCatalog.FinanceBranchesWrite)]
    public async Task<ActionResult<CashRegisterDto>> UpdateRegister(
        string id,
        [FromBody] UpdateCashRegisterDto request,
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        CancellationToken cancellationToken = default)
    {
        var register = await _financeService.UpdateRegisterAsync(id, request, tenantId, cancellationToken);
        return register is null ? NotFound() : Ok(register);
    }

    [HttpGet("shifts")]
    [RequirePermission(PermissionCatalog.FinanceBranchesRead, PermissionCatalog.FinanceTransactionsRead)]
    public async Task<ActionResult<IReadOnlyList<CashierShiftDto>>> GetShifts(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        [FromQuery] string? registerId = null,
        [FromQuery] CashierShiftStatus? status = null,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetShiftsAsync(tenantId, branchId, registerId, status, cancellationToken));

    [HttpPost("shifts/open")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite, PermissionCatalog.FinanceBranchesWrite)]
    public async Task<ActionResult<CashierShiftDto>> OpenShift(
        [FromBody] OpenCashierShiftDto request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CashierUserId))
        {
            request.CashierUserId = _currentUserService.UserId;
        }
        var shift = await _financeService.OpenShiftAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetShiftXReport), new { id = shift.Id, tenantId = shift.TenantId }, shift);
    }

    [HttpPost("shifts/{id}/cash-movement")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<CashShiftMovementDto>> RecordShiftCashMovement(
        string id,
        [FromBody] CashShiftMovementRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.PerformedBy))
        {
            request.PerformedBy = _currentUserService.UserId;
        }
        return Ok(await _financeService.RecordShiftCashMovementAsync(id, request, cancellationToken));
    }

    [HttpGet("shifts/{id}/x-report")]
    [RequirePermission(PermissionCatalog.FinanceReportsRead, PermissionCatalog.FinanceTransactionsRead)]
    public async Task<ActionResult<ShiftReportDto>> GetShiftXReport(
        string id,
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        CancellationToken cancellationToken = default)
    {
        var report = await _financeService.GetShiftXReportAsync(id, tenantId, cancellationToken);
        return report is null ? NotFound() : Ok(report);
    }

    [HttpPost("shifts/{id}/close")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<ShiftReportDto>> CloseShift(
        string id,
        [FromBody] CloseCashierShiftDto request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.ClosedBy))
        {
            request.ClosedBy = _currentUserService.UserId;
        }
        return Ok(await _financeService.CloseShiftAsync(id, request, cancellationToken));
    }

    [HttpPost("shifts/{id}/reconcile")]
    [RequirePermission(PermissionCatalog.FinanceApprovalsUpdate, PermissionCatalog.FinanceTransactionsUpdate)]
    public async Task<ActionResult<CashierShiftDto>> ReconcileShift(
        string id,
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        CancellationToken cancellationToken = default)
    {
        var shift = await _financeService.ReconcileShiftAsync(id, tenantId, cancellationToken);
        return shift is null ? NotFound() : Ok(shift);
    }

    // Inter-Branch Transfers
    [HttpGet("transfers")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsRead)]
    public async Task<ActionResult<IReadOnlyList<InterBranchTransferResultDto>>> GetTransfers(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetTransfersAsync(tenantId, branchId, cancellationToken));

    [HttpPost("transfers")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<InterBranchTransferResultDto>> CreateTransfer(
        [FromBody] CreateInterBranchTransferDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.CreateInterBranchTransferAsync(request, cancellationToken));

    // Customer Receivables (AR 1200)
    [HttpGet("receivables")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsRead, PermissionCatalog.FinanceReportsRead)]
    public async Task<ActionResult<IReadOnlyList<CustomerReceivableDto>>> GetReceivables(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        [FromQuery] string? customerId = null,
        [FromQuery] CustomerReceivableStatus? status = null,
        [FromQuery] bool overdueOnly = false,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetReceivablesAsync(tenantId, branchId, customerId, status, overdueOnly, cancellationToken));

    [HttpPost("receivables/{id}/settle")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<SettleReceivableResultDto>> SettleReceivable(
        string id,
        [FromBody] SettleReceivableDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.SettleReceivableAsync(id, request, cancellationToken));

    // Supplier Payables (AP 2100)
    [HttpGet("payables")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsRead, PermissionCatalog.FinanceReportsRead)]
    public async Task<ActionResult<IReadOnlyList<SupplierPayableDto>>> GetPayables(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        [FromQuery] int? supplierId = null,
        [FromQuery] SupplierPayableStatus? status = null,
        [FromQuery] bool overdueOnly = false,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetPayablesAsync(tenantId, branchId, supplierId, status, overdueOnly, cancellationToken));

    [HttpPost("payables/{id}/pay")]
    [RequirePermission(PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<ActionResult<PaySupplierPayableResultDto>> PaySupplierPayable(
        string id,
        [FromBody] PaySupplierPayableDto request,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.PaySupplierPayableAsync(id, request, cancellationToken));

    // Financial Statements
    [HttpGet("reports/income-statement")]
    [RequirePermission(PermissionCatalog.FinanceReportsRead)]
    public async Task<ActionResult<IncomeStatementDto>> GetIncomeStatement(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetIncomeStatementAsync(tenantId, branchId, from, to, cancellationToken));

    [HttpGet("reports/balance-sheet")]
    [RequirePermission(PermissionCatalog.FinanceReportsRead)]
    public async Task<ActionResult<BalanceSheetDto>> GetBalanceSheet(
        [FromQuery] string tenantId = FinanceDefaults.TenantId,
        [FromQuery] string? branchId = null,
        [FromQuery] DateTime? asOf = null,
        CancellationToken cancellationToken = default)
        => Ok(await _financeService.GetBalanceSheetAsync(tenantId, branchId, asOf, cancellationToken));
}
