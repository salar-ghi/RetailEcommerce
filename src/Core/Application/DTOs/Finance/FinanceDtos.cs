using System.Text.Json.Serialization;
using Application.Common.Json;

namespace Application.DTOs;

public sealed record FinanceMoneyDto(decimal Amount, FinanceCurrency Currency = FinanceCurrency.IRR);

public sealed class FinanceBranchDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;

    [JsonConverter(typeof(FinanceBranchTypeJsonConverter))]
    public FinanceBranchType Type { get; set; } = FinanceBranchType.Supermarket;

    public string? City { get; set; }
    public string? ManagerUserId { get; set; }
    public string? Manager
    {
        get => ManagerUserId;
        set => ManagerUserId = value;
    }
    public bool IsActive { get; set; } = true;
}

public sealed class CreateFinanceBranchDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string? Type { get; set; } = "supermarket";
    public string? City { get; set; }
    public string? Manager { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class UpdateFinanceBranchDto
{
    public string? Name { get; set; }
    public string? Code { get; set; }
    public string? Type { get; set; }
    public string? City { get; set; }
    public string? Manager { get; set; }
    public bool? IsActive { get; set; }
}

public sealed class FinanceAccountDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string? BranchId { get; set; }
    public string LedgerAccountId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? AccountNumber { get; set; }

    [JsonConverter(typeof(FinanceAccountTypeJsonConverter))]
    public FinanceAccountType Type { get; set; } = FinanceAccountType.Bank;

    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public decimal CurrentBalance { get; set; }
    public decimal Balance
    {
        get => CurrentBalance;
        set => CurrentBalance = value;
    }
    public string? BankName { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class CreateFinanceAccountDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Name { get; set; } = string.Empty;
    public string? AccountNumber { get; set; }
    public string Type { get; set; } = "bank";
    public string? BranchId { get; set; }
    public string? Currency { get; set; } = "IRR";
    public decimal Balance { get; set; }
    public bool IsActive { get; set; } = true;
    public string? LedgerAccountId { get; set; }
}

public sealed class ChartOfAccountDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;

    public LedgerAccountType Type { get; set; } = LedgerAccountType.Asset;
    public LedgerAccountNormalBalance NormalBalance { get; set; } = LedgerAccountNormalBalance.Debit;

    public string? ParentAccountId { get; set; }
    public string? ParentId
    {
        get => ParentAccountId;
        set => ParentAccountId = value;
    }

    public bool IsPostingAllowed { get; set; } = true;
    public bool IsSystemAccount { get; set; }
    public bool IsActive { get; set; } = true;

    public string Nature
    {
        get => Type switch
        {
            LedgerAccountType.Asset or LedgerAccountType.ContraAsset => "asset",
            LedgerAccountType.Liability => "liability",
            LedgerAccountType.Equity => "equity",
            LedgerAccountType.Revenue or LedgerAccountType.ContraRevenue => "revenue",
            LedgerAccountType.Expense => "expense",
            _ => "asset"
        };
        set
        {
            Type = value?.ToLowerInvariant() switch
            {
                "asset" => LedgerAccountType.Asset,
                "liability" => LedgerAccountType.Liability,
                "equity" => LedgerAccountType.Equity,
                "revenue" => LedgerAccountType.Revenue,
                "expense" => LedgerAccountType.Expense,
                _ => LedgerAccountType.Asset
            };
            NormalBalance = (Type == LedgerAccountType.Asset || Type == LedgerAccountType.Expense)
                ? LedgerAccountNormalBalance.Debit
                : LedgerAccountNormalBalance.Credit;
        }
    }

    public string Level
    {
        get
        {
            var len = (Code ?? "").Trim().Length;
            if (len <= 1) return "group";
            if (len <= 2) return "general";
            if (len <= 4) return "subsidiary";
            return "detail";
        }
        set { }
    }

    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public decimal Balance { get; set; }
    public List<ChartOfAccountDto> Children { get; set; } = new();
}

public sealed class CreateChartOfAccountDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Nature { get; set; } = "asset";
    public string? Level { get; set; } = "general";
    public string? ParentId { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class CostCenterDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class CreateCostCenterDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class FinancialTransactionDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Code { get; set; } = string.Empty;

    [JsonConverter(typeof(FinancialTransactionStatusJsonConverter))]
    public FinancialTransactionStatus Status { get; set; } = FinancialTransactionStatus.Completed;

    [JsonIgnore]
    public FinanceSourceDocumentType SourceDocumentType { get; set; } = FinanceSourceDocumentType.ManualJournal;

    public string? SourceDocumentId { get; set; }
    public string? PaymentId { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Reference
    {
        get => SourceDocumentId;
        set => SourceDocumentId = value;
    }

    [JsonIgnore]
    public FinanceTransactionDirection Direction { get; set; } = FinanceTransactionDirection.Debit;

    public string Type
    {
        get
        {
            return SourceDocumentType switch
            {
                FinanceSourceDocumentType.SalesOrder => "sale",
                FinanceSourceDocumentType.CustomerRefund => "refund",
                FinanceSourceDocumentType.PurchaseOrder => "purchase",
                FinanceSourceDocumentType.Payroll => "salary",
                FinanceSourceDocumentType.RecurringBill => "bill",
                FinanceSourceDocumentType.TaxSettlement => "tax",
                FinanceSourceDocumentType.BankTransfer => "transfer",
                _ => Direction == FinanceTransactionDirection.Debit ? "income_other" : "expense"
            };
        }
        set
        {
            SourceDocumentType = value?.ToLowerInvariant() switch
            {
                "sale" => FinanceSourceDocumentType.SalesOrder,
                "refund" => FinanceSourceDocumentType.CustomerRefund,
                "purchase" => FinanceSourceDocumentType.PurchaseOrder,
                "salary" => FinanceSourceDocumentType.Payroll,
                "bill" => FinanceSourceDocumentType.RecurringBill,
                "tax" => FinanceSourceDocumentType.TaxSettlement,
                "transfer" => FinanceSourceDocumentType.BankTransfer,
                _ => FinanceSourceDocumentType.ManualJournal
            };
        }
    }

    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;

    [JsonIgnore]
    public FinancePaymentMethod PaymentMethodEnum { get; set; } = FinancePaymentMethod.Cash;

    [JsonConverter(typeof(FinancePaymentMethodJsonConverter))]
    public FinancePaymentMethod PaymentMethod
    {
        get => PaymentMethodEnum;
        set => PaymentMethodEnum = value;
    }

    public string Method
    {
        get => PaymentMethodEnum switch
        {
            FinancePaymentMethod.Cash => "cash",
            FinancePaymentMethod.Card => "card",
            FinancePaymentMethod.BankTransfer => "bank_transfer",
            FinancePaymentMethod.OnlineGateway => "online_gateway",
            FinancePaymentMethod.Cheque => "cheque",
            FinancePaymentMethod.Wallet => "wallet",
            _ => "cash"
        };
        set
        {
            PaymentMethodEnum = value?.ToLowerInvariant() switch
            {
                "cash" => FinancePaymentMethod.Cash,
                "card" => FinancePaymentMethod.Card,
                "bank_transfer" or "banktransfer" => FinancePaymentMethod.BankTransfer,
                "online_gateway" or "onlinegateway" => FinancePaymentMethod.OnlineGateway,
                "cheque" => FinancePaymentMethod.Cheque,
                "wallet" => FinancePaymentMethod.Wallet,
                _ => FinancePaymentMethod.Cash
            };
        }
    }

    public string FinanceAccountId { get; set; } = string.Empty;
    public string AccountId
    {
        get => FinanceAccountId;
        set => FinanceAccountId = value;
    }

    public string? BranchId { get; set; }
    public string? CostCenterId { get; set; }
    public string? JournalEntryId { get; set; }
    public string? Category { get; set; }
    public string? CounterpartyId { get; set; }
    public string? CounterpartyName { get; set; }
    public string? Counterparty
    {
        get => CounterpartyName;
        set => CounterpartyName = value;
    }
    public string? Description { get; set; }

    [JsonIgnore]
    public DateTime TransactionDate { get; set; } = DateTime.UtcNow;

    public string Date
    {
        get => TransactionDate.ToString("o");
        set
        {
            if (DateTime.TryParse(value, out var d))
            {
                TransactionDate = d;
            }
        }
    }

    public string? CreatedBy { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedOn { get; set; }
    public bool IsAutomated { get; set; }
}

public class CreateFinancialTransactionDto
{
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public FinanceSourceDocumentType SourceDocumentType { get; set; } = FinanceSourceDocumentType.ManualJournal;
    public string? SourceDocumentId { get; set; }
    public string? PaymentId { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? Reference
    {
        get => SourceDocumentId;
        set => SourceDocumentId = value;
    }

    public string? Type { get; set; }

    public FinanceTransactionDirection Direction { get; set; } = FinanceTransactionDirection.Debit;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public FinancePaymentMethod PaymentMethod { get; set; } = FinancePaymentMethod.Cash;
    public string? Method { get; set; }

    public string FinanceAccountId { get; set; } = string.Empty;
    public string AccountId
    {
        get => FinanceAccountId;
        set => FinanceAccountId = value;
    }

    public string? BranchId { get; set; }
    public string? CostCenterId { get; set; }
    public string? Category { get; set; }
    public string? CounterpartyId { get; set; }
    public string? CounterpartyName { get; set; }
    public string? Counterparty
    {
        get => CounterpartyName;
        set => CounterpartyName = value;
    }
    public string? Description { get; set; }
    public DateTime? TransactionDate { get; set; }
    public string? Date { get; set; }
    public bool AutoPost { get; set; } = true;
}

public sealed class UpdateFinancialTransactionDto : CreateFinancialTransactionDto
{
    public FinancialTransactionStatus? Status { get; set; }
    public string? StatusString { get; set; }
}

public sealed class TransactionQueryParams
{
    public int? PageIndex { get; set; }
    public int? PageSize { get; set; }
    public string? Search { get; set; }
    public string? SortBy { get; set; }
    public string? Type { get; set; }
    public string? Status { get; set; }
    public string? BranchId { get; set; }
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
}

public sealed class PagedResult<T>
{
    public IReadOnlyList<T> Items { get; set; } = Array.Empty<T>();
    public int TotalCount { get; set; }
    public int PageIndex { get; set; }
    public int PageSize { get; set; }
}

public sealed class ApprovalDecisionDto
{
    public string ApproverUserId { get; set; } = string.Empty;
    public string Approver
    {
        get => ApproverUserId;
        set => ApproverUserId = value;
    }
    public string? Note { get; set; }
}

public sealed class FinancialApprovalLogDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string EntityName { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string TransactionId
    {
        get => EntityId;
        set => EntityId = value;
    }
    public string ApproverUserId { get; set; } = string.Empty;
    public string Approver
    {
        get => ApproverUserId;
        set => ApproverUserId = value;
    }

    [JsonIgnore]
    public ApprovalDecision Decision { get; set; } = ApprovalDecision.Approved;

    public string Action
    {
        get => Decision switch
        {
            ApprovalDecision.Approved => "approved",
            ApprovalDecision.Rejected => "rejected",
            _ => "approved"
        };
        set
        {
            Decision = value?.ToLowerInvariant() switch
            {
                "approved" => ApprovalDecision.Approved,
                "rejected" => ApprovalDecision.Rejected,
                _ => ApprovalDecision.Approved
            };
        }
    }

    public string? Note { get; set; }

    [JsonIgnore]
    public DateTime DecisionDate { get; set; } = DateTime.UtcNow;

    public string Date
    {
        get => DecisionDate.ToString("o");
        set
        {
            if (DateTime.TryParse(value, out var d)) DecisionDate = d;
        }
    }

    public decimal? AmountThreshold { get; set; }
}

public sealed class RecurringBillDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;

    public string? BranchId { get; set; }
    public string FinanceAccountId { get; set; } = string.Empty;
    public string AccountId
    {
        get => FinanceAccountId;
        set => FinanceAccountId = value;
    }

    [JsonConverter(typeof(RecurrenceCycleJsonConverter))]
    public RecurrenceCycle Cycle { get; set; } = RecurrenceCycle.Monthly;

    public DateTime NextDueDate { get; set; } = DateTime.UtcNow;
    public bool AutoPay { get; set; }
    public string? VendorName { get; set; }
    public string? Vendor
    {
        get => VendorName;
        set => VendorName = value;
    }
    public bool IsActive { get; set; } = true;
}

public sealed class CreateRecurringBillDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "utility";
    public decimal Amount { get; set; }
    public string? Currency { get; set; } = "IRR";
    public string? BranchId { get; set; }
    public string? AccountId { get; set; }
    public string? FinanceAccountId { get; set; }
    public string? Cycle { get; set; } = "monthly";
    public string? NextDueDate { get; set; }
    public bool AutoPay { get; set; }
    public string? Vendor { get; set; }
    public string? VendorName { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class UpdateRecurringBillDto
{
    public string? Name { get; set; }
    public string? Category { get; set; }
    public decimal? Amount { get; set; }
    public string? Currency { get; set; }
    public string? BranchId { get; set; }
    public string? AccountId { get; set; }
    public string? Cycle { get; set; }
    public string? NextDueDate { get; set; }
    public bool? AutoPay { get; set; }
    public string? Vendor { get; set; }
    public bool? IsActive { get; set; }
}

public sealed class ToggleBillAutoPayDto
{
    public bool AutoPay { get; set; }
}

public sealed class PayBillDto
{
    public string AccountId { get; set; } = string.Empty;
    public string? Note { get; set; }
    public string? PaymentDate { get; set; }
}

public sealed class PayBillResultDto
{
    public bool Success { get; set; }
    public string? TransactionId { get; set; }
}

public sealed class PayrollLineDto
{
    public string Id { get; set; } = string.Empty;
    public string PayrollRunId { get; set; } = string.Empty;
    public string EmployeeId { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string? Position { get; set; }
    public string? BranchId { get; set; }
    public decimal BaseSalary { get; set; }
    public decimal Bonus { get; set; }
    public decimal Deductions { get; set; }
    public decimal TaxWithheld { get; set; }
    public decimal InsuranceWithheld { get; set; }
    public decimal NetPay { get; set; }

    [JsonConverter(typeof(PayrollRunStatusJsonConverter))]
    public PayrollRunStatus Status { get; set; } = PayrollRunStatus.Draft;

    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? Period { get; set; }
    public string? PaymentDate { get; set; }
    public bool? AutoPay { get; set; }
}

public sealed class CreatePayrollEntryDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string EmployeeId { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public string? Position { get; set; }
    public string? BranchId { get; set; }
    public decimal BaseSalary { get; set; }
    public decimal? Bonus { get; set; }
    public decimal? Deductions { get; set; }
    public decimal? NetPay { get; set; }
    public string? Currency { get; set; } = "IRR";
    public string Period { get; set; } = string.Empty;
    public string? Status { get; set; } = "pending";
    public string? PaymentDate { get; set; }
    public bool? AutoPay { get; set; }
}

public sealed class PayPayrollEntryDto
{
    public string AccountId { get; set; } = string.Empty;
    public string? Note { get; set; }
}

public sealed class RunPayrollCycleDto
{
    public string Period { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public string AccountId { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
}

public sealed class RunPayrollCycleResultDto
{
    public bool Success { get; set; }
    public int ProcessedCount { get; set; }
    public decimal TotalAmount { get; set; }
}

public sealed class JournalEntryLineDto
{
    public string? Id { get; set; }
    public string AccountId { get; set; } = string.Empty;
    public string? AccountCode { get; set; }
    public string? AccountName { get; set; }
    public string? CostCenterId { get; set; }
    public string? CostCenterName { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string? Description { get; set; }
}

public sealed class JournalEntryDto
{
    public string Id { get; set; } = string.Empty;
    public string EntryNumber { get; set; } = string.Empty;
    public string Date { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public string Status { get; set; } = "posted";
    public decimal TotalDebit { get; set; }
    public decimal TotalCredit { get; set; }
    public List<JournalEntryLineDto> Lines { get; set; } = new();
    public string? CreatedBy { get; set; }
    public string? ApprovedBy { get; set; }
    public string? ReversalOfJournalEntryId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}

public sealed class CreateJournalEntryLineDto
{
    public string? Id { get; set; }
    public string AccountId { get; set; } = string.Empty;
    public string? FinanceAccountId { get; set; }
    public string? CostCenterId { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string? Description { get; set; }
}

public sealed class CreateJournalEntryDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string? EntryNumber { get; set; }
    public string? Date { get; set; }
    public string Description { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public string? Status { get; set; } = "posted";
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public decimal? TotalDebit { get; set; }
    public decimal? TotalCredit { get; set; }
    public List<CreateJournalEntryLineDto> Lines { get; set; } = new();
}

public sealed class JournalEntryQueryParams
{
    public int? PageIndex { get; set; }
    public int? PageSize { get; set; }
    public string? Search { get; set; }
    public string? BranchId { get; set; }
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
}

public sealed class TrialBalanceItemDto
{
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public string Level { get; set; } = "general";
    public string Nature { get; set; } = "asset";
    public decimal OpeningDebit { get; set; }
    public decimal OpeningCredit { get; set; }
    public decimal TurnoverDebit { get; set; }
    public decimal TurnoverCredit { get; set; }
    public decimal ClosingDebit { get; set; }
    public decimal ClosingCredit { get; set; }
}

public sealed class CashFlowPointDto
{
    public string Date { get; set; } = string.Empty;

    [JsonIgnore]
    public DateOnly DateOnly
    {
        get => DateOnly.TryParse(Date, out var d) ? d : default;
        set => Date = value.ToString("yyyy-MM-dd");
    }

    public decimal Income { get; set; }
    public decimal Expense { get; set; }
    public decimal Net => Income - Expense;

    public CashFlowPointDto() { }

    public CashFlowPointDto(DateOnly date, decimal income, decimal expense)
    {
        DateOnly = date;
        Income = income;
        Expense = expense;
    }
}

public sealed class BranchPerformanceDto
{
    public string? BranchId { get; set; }
    public string BranchName { get; set; } = string.Empty;
    public decimal Income { get; set; }
    public decimal Expense { get; set; }
    public decimal Profit => Income - Expense;
    public int Orders { get; set; }
}

public sealed class FinanceOverviewDto
{
    public decimal TotalIncome { get; set; }
    public decimal TotalExpense { get; set; }
    public decimal NetProfit => TotalIncome - TotalExpense;
    public decimal CashOnHand { get; set; }
    public int PendingApprovals { get; set; }
    public decimal PendingApprovalAmount { get; set; }
    public int ScheduledPayments { get; set; }
    public int BranchCount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
}

public sealed class RecordOrderFinanceDto
{
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string OrderId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? PaymentId { get; set; }
    public string? IdempotencyKey { get; set; }
    public string FinanceAccountId { get; set; } = string.Empty;
    public string AccountId
    {
        get => FinanceAccountId;
        set => FinanceAccountId = value;
    }
    public string? BranchId { get; set; }
    public FinancePaymentMethod PaymentMethod { get; set; } = FinancePaymentMethod.OnlineGateway;
    public string? CounterpartyId { get; set; }
    public string? CounterpartyName { get; set; }
}

public sealed class RecordOrderRefundDto
{
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string OrderId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? PaymentId { get; set; }
    public string? IdempotencyKey { get; set; }
    public string FinanceAccountId { get; set; } = string.Empty;
    public string AccountId
    {
        get => FinanceAccountId;
        set => FinanceAccountId = value;
    }
    public string? BranchId { get; set; }
    public FinancePaymentMethod PaymentMethod { get; set; } = FinancePaymentMethod.OnlineGateway;
    public string? CounterpartyId { get; set; }
    public string? CounterpartyName { get; set; }
    public string? Description { get; set; }
    public DateTime? RefundDate { get; set; }
}

public sealed class RecordInventoryCogsDto
{
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string OrderId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? BranchId { get; set; }
    public string? Description { get; set; }
    public DateTime? AccountingDate { get; set; }
}

public sealed class ReverseFinanceRequestDto
{
    public string Reason { get; set; } = string.Empty;
    public string? UserId { get; set; }
}

public sealed class AccountingPeriodDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Name { get; set; } = string.Empty;
    public DateTime StartsOn { get; set; }
    public DateTime EndsOn { get; set; }
    public AccountingPeriodStatus Status { get; set; } = AccountingPeriodStatus.Open;
    public bool IsClosed { get; set; }
    public DateTime? ClosedOn { get; set; }
    public string? ClosedBy { get; set; }
    public DateTime? LockedOn { get; set; }
    public string? LockedBy { get; set; }
}

public sealed class CreateAccountingPeriodDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string Name { get; set; } = string.Empty;
    public DateTime StartsOn { get; set; }
    public DateTime EndsOn { get; set; }
}

public sealed class AccountingPeriodActionDto
{
    public string? UserId { get; set; }
}

public sealed class OnlineStoreFinanceDefaultsDto
{
    public string BranchId { get; set; } = string.Empty;
    public string BranchName { get; set; } = string.Empty;
    public string FinanceAccountId { get; set; } = string.Empty;
    public string FinanceAccountName { get; set; } = string.Empty;
}

public sealed class CashRegisterDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string BranchId { get; set; } = string.Empty;
    public string? BranchName { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string FinanceAccountId { get; set; } = string.Empty;
    public string? FinanceAccountName { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class CreateCashRegisterDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string BranchId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Code { get; set; } = string.Empty;
    public string FinanceAccountId { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}

public sealed class UpdateCashRegisterDto
{
    public string? Name { get; set; }
    public string? Code { get; set; }
    public string? FinanceAccountId { get; set; }
    public bool? IsActive { get; set; }
}

public sealed class CashierShiftDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string RegisterId { get; set; } = string.Empty;
    public string? RegisterName { get; set; }
    public string BranchId { get; set; } = string.Empty;
    public string? BranchName { get; set; }
    public string CashierUserId { get; set; } = string.Empty;
    public DateTime OpenedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public decimal OpeningFloat { get; set; }
    public decimal ExpectedCash { get; set; }
    public decimal? CountedCash { get; set; }
    public decimal? Variance { get; set; }
    public CashierShiftStatus Status { get; set; } = CashierShiftStatus.Open;
    public string? ClosingNotes { get; set; }
    public string? VarianceJournalEntryId { get; set; }
}

public sealed class OpenCashierShiftDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string RegisterId { get; set; } = string.Empty;
    public string? CashierUserId { get; set; }
    public decimal OpeningFloat { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
}

public sealed class CashShiftMovementRequestDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public CashShiftMovementType Type { get; set; } = CashShiftMovementType.CashDrop;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? DestinationAccountId { get; set; }
    public string? Reason { get; set; }
    public string? PerformedBy { get; set; }
}

public sealed class CashShiftMovementDto
{
    public string Id { get; set; } = string.Empty;
    public string ShiftId { get; set; } = string.Empty;
    public CashShiftMovementType Type { get; set; }
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? CounterpartyAccountId { get; set; }
    public string? JournalEntryId { get; set; }
    public string? Reason { get; set; }
    public string? PerformedBy { get; set; }
    public DateTime OccurredAt { get; set; }
    public decimal ExpectedCashAfter { get; set; }
}

public sealed class CloseCashierShiftDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public decimal CountedCash { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? ClosingNotes { get; set; }
    public string? ClosedBy { get; set; }
}

public sealed class ShiftReportDto
{
    public string ShiftId { get; set; } = string.Empty;
    public string RegisterId { get; set; } = string.Empty;
    public string? RegisterName { get; set; }
    public string BranchId { get; set; } = string.Empty;
    public string? BranchName { get; set; }
    public string CashierUserId { get; set; } = string.Empty;
    public CashierShiftStatus Status { get; set; }
    public bool IsZReport { get; set; }
    public DateTime OpenedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public DateTime GeneratedAt { get; set; }
    public int OrderCount { get; set; }
    public decimal OpeningFloat { get; set; }
    public decimal CashSales { get; set; }
    public decimal CardPosSales { get; set; }
    public decimal WalletSales { get; set; }
    public decimal BankTransferSales { get; set; }
    public decimal CreditSales { get; set; }
    public decimal GrossSales { get; set; }
    public decimal CashRefunds { get; set; }
    public decimal TotalRefunds { get; set; }
    public decimal NetSales { get; set; }
    public decimal CashInTotal { get; set; }
    public decimal CashDropTotal { get; set; }
    public decimal ExpectedCash { get; set; }
    public decimal? CountedCash { get; set; }
    public decimal? Variance { get; set; }
    public string? VarianceJournalEntryId { get; set; }
    public string? ClosingNotes { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public List<CashShiftMovementDto> Movements { get; set; } = new();
}

public sealed class CreateInterBranchTransferDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public string SourceAccountId { get; set; } = string.Empty;
    public string DestinationAccountId { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? TransferReference { get; set; }
    public string? Description { get; set; }
    public DateTime? TransferDate { get; set; }
    public string? IdempotencyKey { get; set; }
}

public sealed class InterBranchTransferResultDto
{
    public string TransferReference { get; set; } = string.Empty;
    public string JournalEntryId { get; set; } = string.Empty;
    public string JournalNumber { get; set; } = string.Empty;
    public string SourceTransactionId { get; set; } = string.Empty;
    public string DestinationTransactionId { get; set; } = string.Empty;
    public string SourceAccountId { get; set; } = string.Empty;
    public string? SourceBranchId { get; set; }
    public decimal SourceNewBalance { get; set; }
    public string DestinationAccountId { get; set; } = string.Empty;
    public string? DestinationBranchId { get; set; }
    public decimal DestinationNewBalance { get; set; }
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public DateTime TransferDate { get; set; }
    public string? Description { get; set; }
}

// Inventory Purchase Integration
public sealed class RecordInventoryPurchaseDto
{
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public long InventoryBatchId { get; set; }
    public string BatchNumber { get; set; } = string.Empty;
    public int? SupplierId { get; set; }
    public string? BranchId { get; set; }
    public string? FinanceAccountId { get; set; }
    public InventoryPaymentMode PaymentMode { get; set; } = InventoryPaymentMode.SupplierCredit;
    public decimal TotalCost { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string? InvoiceNumber { get; set; }
    public DateTime? DueDate { get; set; }
    public DateTime? PurchaseDate { get; set; }
    public string? Notes { get; set; }
}

public sealed class InventoryPurchaseResultDto
{
    public string JournalEntryId { get; set; } = string.Empty;
    public string JournalNumber { get; set; } = string.Empty;
    public string? TransactionId { get; set; }
    public string? SupplierPayableId { get; set; }
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
}

// Customer Credit / Accounts Receivable (1200)
public sealed class RecordCustomerCreditDto
{
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string OrderId { get; set; } = string.Empty;
    public string CustomerId { get; set; } = string.Empty;
    public string? BranchId { get; set; }
    public string? PaymentId { get; set; }
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public DateTime? DueDate { get; set; }
    public DateTime? AccountingDate { get; set; }
    public string? Notes { get; set; }
}

public sealed class CustomerReceivableDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string? BranchId { get; set; }
    public string CustomerId { get; set; } = string.Empty;
    public string? CustomerName { get; set; }
    public string OrderId { get; set; } = string.Empty;
    public string? PaymentId { get; set; }
    public string? JournalEntryId { get; set; }
    public decimal OriginalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public DateTime? DueDate { get; set; }
    public CustomerReceivableStatus Status { get; set; }
    public bool IsOverdue { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedTime { get; set; }
}

public sealed class SettleReceivableDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string FinanceAccountId { get; set; } = string.Empty;
    public FinancePaymentMethod PaymentMethod { get; set; } = FinancePaymentMethod.BankTransfer;
    public string? Note { get; set; }
    public DateTime? SettlementDate { get; set; }
    public string? IdempotencyKey { get; set; }
}

public sealed class SettleReceivableResultDto
{
    public CustomerReceivableDto Receivable { get; set; } = new();
    public FinancialTransactionDto Transaction { get; set; } = new();
}

// Supplier Payables / Accounts Payable (2100)
public sealed class SupplierPayableDto
{
    public string Id { get; set; } = string.Empty;
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string? BranchId { get; set; }
    public int SupplierId { get; set; }
    public string? SupplierName { get; set; }
    public long? InventoryBatchId { get; set; }
    public string? InvoiceNumber { get; set; }
    public string? JournalEntryId { get; set; }
    public decimal OriginalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    public DateTime? DueDate { get; set; }
    public SupplierPayableStatus Status { get; set; }
    public bool IsOverdue { get; set; }
    public string? Notes { get; set; }
    public DateTime CreatedTime { get; set; }
}

public sealed class PaySupplierPayableDto
{
    public string? TenantId { get; set; } = FinanceDefaults.TenantId;
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string FinanceAccountId { get; set; } = string.Empty;
    public FinancePaymentMethod PaymentMethod { get; set; } = FinancePaymentMethod.BankTransfer;
    public string? Note { get; set; }
    public DateTime? PaymentDate { get; set; }
    public string? IdempotencyKey { get; set; }
}

public sealed class PaySupplierPayableResultDto
{
    public SupplierPayableDto Payable { get; set; } = new();
    public FinancialTransactionDto Transaction { get; set; } = new();
}

// Financial Statements
public sealed class OperatingExpenseLineDto
{
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
}

public sealed class IncomeStatementDto
{
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string? BranchId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public decimal GrossSales { get; set; }
    public decimal SalesReturns { get; set; }
    public decimal NetSales { get; set; }
    public decimal ShippingRevenue { get; set; }
    public decimal COGS { get; set; }
    public decimal GrossProfit { get; set; }
    public decimal GrossMarginPercent { get; set; }
    public List<OperatingExpenseLineDto> OperatingExpenses { get; set; } = new();
    public decimal TotalOperatingExpenses { get; set; }
    public decimal NetProfit { get; set; }
}

public sealed class BalanceSheetLineDto
{
    public string AccountCode { get; set; } = string.Empty;
    public string AccountName { get; set; } = string.Empty;
    public decimal Balance { get; set; }
}

public sealed class BalanceSheetDto
{
    public string TenantId { get; set; } = FinanceDefaults.TenantId;
    public string? BranchId { get; set; }
    public DateTime? AsOf { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public List<BalanceSheetLineDto> Assets { get; set; } = new();
    public List<BalanceSheetLineDto> Liabilities { get; set; } = new();
    public List<BalanceSheetLineDto> Equity { get; set; } = new();
    public decimal TotalAssets { get; set; }
    public decimal TotalLiabilities { get; set; }
    public decimal TotalEquity { get; set; }
    public decimal TotalLiabilitiesAndEquity { get; set; }
    public bool IsBalanced { get; set; }
}

public static class FinanceDefaults
{
    public const string TenantId = "default-tenant";
}
