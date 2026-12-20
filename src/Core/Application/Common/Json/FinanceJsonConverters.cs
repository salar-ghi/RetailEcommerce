using System.Text.Json;
using System.Text.Json.Serialization;
using Domain.Enums;

namespace Application.Common.Json;

public sealed class FinanceBranchTypeJsonConverter : JsonConverter<FinanceBranchType>
{
    public override FinanceBranchType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intVal))
        {
            return (FinanceBranchType)intVal;
        }

        var str = reader.GetString();
        if (string.IsNullOrWhiteSpace(str)) return FinanceBranchType.Supermarket;

        return str.ToLowerInvariant() switch
        {
            "supermarket" => FinanceBranchType.Supermarket,
            "chain_store" or "chainstore" => FinanceBranchType.ChainStore,
            "hypermarket" => FinanceBranchType.Hypermarket,
            "online" or "onlinestore" => FinanceBranchType.OnlineStore,
            "warehouse" => FinanceBranchType.Warehouse,
            "headoffice" or "head_office" => FinanceBranchType.HeadOffice,
            _ => Enum.TryParse<FinanceBranchType>(str, true, out var parsed) ? parsed : FinanceBranchType.Supermarket
        };
    }

    public override void Write(Utf8JsonWriter writer, FinanceBranchType value, JsonSerializerOptions options)
    {
        var str = value switch
        {
            FinanceBranchType.Supermarket => "supermarket",
            FinanceBranchType.ChainStore => "chain_store",
            FinanceBranchType.Hypermarket => "chain_store",
            FinanceBranchType.OnlineStore => "online",
            FinanceBranchType.Warehouse => "warehouse",
            FinanceBranchType.HeadOffice => "chain_store",
            _ => "supermarket"
        };
        writer.WriteStringValue(str);
    }
}

public sealed class FinanceAccountTypeJsonConverter : JsonConverter<FinanceAccountType>
{
    public override FinanceAccountType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intVal))
        {
            return (FinanceAccountType)intVal;
        }

        var str = reader.GetString();
        if (string.IsNullOrWhiteSpace(str)) return FinanceAccountType.Bank;

        return str.ToLowerInvariant() switch
        {
            "cash" => FinanceAccountType.Cash,
            "bank" => FinanceAccountType.Bank,
            "gateway" or "paymentgateway" or "online_gateway" => FinanceAccountType.PaymentGateway,
            "wallet" or "digitalwallet" => FinanceAccountType.DigitalWallet,
            "petty_cash" or "pettycash" => FinanceAccountType.PettyCash,
            "clearing" => FinanceAccountType.Clearing,
            _ => Enum.TryParse<FinanceAccountType>(str, true, out var parsed) ? parsed : FinanceAccountType.Bank
        };
    }

    public override void Write(Utf8JsonWriter writer, FinanceAccountType value, JsonSerializerOptions options)
    {
        var str = value switch
        {
            FinanceAccountType.Cash => "cash",
            FinanceAccountType.Bank => "bank",
            FinanceAccountType.PaymentGateway => "gateway",
            FinanceAccountType.DigitalWallet => "wallet",
            FinanceAccountType.PettyCash => "petty_cash",
            FinanceAccountType.Clearing => "gateway",
            _ => "bank"
        };
        writer.WriteStringValue(str);
    }
}

public sealed class FinancialTransactionStatusJsonConverter : JsonConverter<FinancialTransactionStatus>
{
    public override FinancialTransactionStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intVal))
        {
            return (FinancialTransactionStatus)intVal;
        }

        var str = reader.GetString();
        if (string.IsNullOrWhiteSpace(str)) return FinancialTransactionStatus.PendingApproval;

        return str.ToLowerInvariant() switch
        {
            "pending" or "pendingapproval" => FinancialTransactionStatus.PendingApproval,
            "approved" => FinancialTransactionStatus.Approved,
            "completed" => FinancialTransactionStatus.Completed,
            "rejected" => FinancialTransactionStatus.Rejected,
            "scheduled" => FinancialTransactionStatus.Scheduled,
            "cancelled" => FinancialTransactionStatus.Cancelled,
            "reversed" => FinancialTransactionStatus.Reversed,
            _ => Enum.TryParse<FinancialTransactionStatus>(str, true, out var parsed) ? parsed : FinancialTransactionStatus.PendingApproval
        };
    }

    public override void Write(Utf8JsonWriter writer, FinancialTransactionStatus value, JsonSerializerOptions options)
    {
        var str = value switch
        {
            FinancialTransactionStatus.PendingApproval => "pending",
            FinancialTransactionStatus.Approved => "approved",
            FinancialTransactionStatus.Completed => "completed",
            FinancialTransactionStatus.Rejected => "rejected",
            FinancialTransactionStatus.Scheduled => "scheduled",
            FinancialTransactionStatus.Cancelled => "rejected",
            FinancialTransactionStatus.Reversed => "reversed",
            _ => "completed"
        };
        writer.WriteStringValue(str);
    }
}

public sealed class FinancePaymentMethodJsonConverter : JsonConverter<FinancePaymentMethod>
{
    public override FinancePaymentMethod Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intVal))
        {
            return (FinancePaymentMethod)intVal;
        }

        var str = reader.GetString();
        if (string.IsNullOrWhiteSpace(str)) return FinancePaymentMethod.Cash;

        return str.ToLowerInvariant() switch
        {
            "cash" => FinancePaymentMethod.Cash,
            "card" => FinancePaymentMethod.Card,
            "bank_transfer" or "banktransfer" => FinancePaymentMethod.BankTransfer,
            "online_gateway" or "onlinegateway" => FinancePaymentMethod.OnlineGateway,
            "cheque" => FinancePaymentMethod.Cheque,
            "wallet" => FinancePaymentMethod.Wallet,
            _ => Enum.TryParse<FinancePaymentMethod>(str, true, out var parsed) ? parsed : FinancePaymentMethod.Cash
        };
    }

    public override void Write(Utf8JsonWriter writer, FinancePaymentMethod value, JsonSerializerOptions options)
    {
        var str = value switch
        {
            FinancePaymentMethod.Cash => "cash",
            FinancePaymentMethod.Card => "card",
            FinancePaymentMethod.BankTransfer => "bank_transfer",
            FinancePaymentMethod.OnlineGateway => "online_gateway",
            FinancePaymentMethod.Cheque => "cheque",
            FinancePaymentMethod.Wallet => "wallet",
            _ => "cash"
        };
        writer.WriteStringValue(str);
    }
}

public sealed class RecurrenceCycleJsonConverter : JsonConverter<RecurrenceCycle>
{
    public override RecurrenceCycle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intVal))
        {
            return (RecurrenceCycle)intVal;
        }

        var str = reader.GetString();
        if (string.IsNullOrWhiteSpace(str)) return RecurrenceCycle.Monthly;

        return str.ToLowerInvariant() switch
        {
            "weekly" => RecurrenceCycle.Weekly,
            "monthly" => RecurrenceCycle.Monthly,
            "quarterly" => RecurrenceCycle.Quarterly,
            "yearly" => RecurrenceCycle.Yearly,
            _ => Enum.TryParse<RecurrenceCycle>(str, true, out var parsed) ? parsed : RecurrenceCycle.Monthly
        };
    }

    public override void Write(Utf8JsonWriter writer, RecurrenceCycle value, JsonSerializerOptions options)
    {
        var str = value switch
        {
            RecurrenceCycle.Weekly => "weekly",
            RecurrenceCycle.Monthly => "monthly",
            RecurrenceCycle.Quarterly => "quarterly",
            RecurrenceCycle.Yearly => "yearly",
            _ => "monthly"
        };
        writer.WriteStringValue(str);
    }
}

public sealed class PayrollRunStatusJsonConverter : JsonConverter<PayrollRunStatus>
{
    public override PayrollRunStatus Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var intVal))
        {
            return (PayrollRunStatus)intVal;
        }

        var str = reader.GetString();
        if (string.IsNullOrWhiteSpace(str)) return PayrollRunStatus.Draft;

        return str.ToLowerInvariant() switch
        {
            "pending" => PayrollRunStatus.PendingApproval,
            "scheduled" => PayrollRunStatus.Approved,
            "paid" => PayrollRunStatus.Paid,
            "draft" => PayrollRunStatus.Draft,
            "cancelled" => PayrollRunStatus.Cancelled,
            _ => Enum.TryParse<PayrollRunStatus>(str, true, out var parsed) ? parsed : PayrollRunStatus.Draft
        };
    }

    public override void Write(Utf8JsonWriter writer, PayrollRunStatus value, JsonSerializerOptions options)
    {
        var str = value switch
        {
            PayrollRunStatus.Draft or PayrollRunStatus.PendingApproval => "pending",
            PayrollRunStatus.Approved => "scheduled",
            PayrollRunStatus.Paid => "paid",
            _ => "pending"
        };
        writer.WriteStringValue(str);
    }
}
