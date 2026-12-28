namespace Application.DTOs;

public sealed class GatewayInitRequest
{
    public string OrderId { get; set; } = string.Empty;
    public string PaymentId { get; set; } = string.Empty;
    /// <summary>Amount in canonical currency (IRR unless Currency specifies otherwise).</summary>
    public decimal Amount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
    public string Description { get; set; } = string.Empty;
    public string CallbackUrl { get; set; } = string.Empty;
    public string? CustomerEmail { get; set; }
    public string? CustomerMobile { get; set; }
}

public sealed class GatewayInitResult
{
    public bool Success { get; set; }
    public string? Authority { get; set; }
    public string? PaymentUrl { get; set; }
    /// <summary>Gateway fee converted to canonical currency (IRR) when provided.</summary>
    public decimal? Fee { get; set; }
    public string? RawCode { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class GatewayVerifyRequest
{
    public string OrderId { get; set; } = string.Empty;
    public string PaymentId { get; set; } = string.Empty;
    public string Authority { get; set; } = string.Empty;
    /// <summary>Expected amount in canonical currency (IRR unless Currency specifies otherwise).</summary>
    public decimal ExpectedAmount { get; set; }
    public FinanceCurrency Currency { get; set; } = FinanceCurrency.IRR;
}

public sealed class GatewayVerifyResult
{
    public bool IsVerified { get; set; }
    public bool AlreadyVerified { get; set; }
    public string? RefId { get; set; }
    public string? CardPanMasked { get; set; }
    public string? CardHash { get; set; }
    /// <summary>Gateway fee converted to canonical currency (IRR) when provided.</summary>
    public decimal? Fee { get; set; }
    public string? RawCode { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class GatewaySessionDto
{
    public string OrderId { get; set; } = string.Empty;
    public string PaymentId { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string PaymentUrl { get; set; } = string.Empty;
    public string Authority { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
}

public sealed class StorefrontOrderResponseDto
{
    public OrderDto Order { get; set; } = new();
    public string? PaymentUrl { get; set; }
    public string? Authority { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public bool IsShippingFreightCollect { get; set; }
}

public sealed class GatewayCallbackResultDto
{
    public bool Success { get; set; }
    public bool AlreadyProcessed { get; set; }
    public string? OrderId { get; set; }
    public string? PaymentId { get; set; }
    public string? RefId { get; set; }
    public string? Reason { get; set; }
    public string RedirectUrl { get; set; } = string.Empty;
}

public sealed class RetryPaymentRequestDto
{
    public string? Provider { get; set; }
}

public sealed class RetryPaymentResponseDto
{
    public string OrderId { get; set; } = string.Empty;
    public string PaymentId { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string PaymentUrl { get; set; } = string.Empty;
    public string Authority { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
}

public sealed class OrderPaymentStatusDto
{
    public string OrderId { get; set; } = string.Empty;
    public string OrderStatus { get; set; } = string.Empty;
    public string PaymentStatus { get; set; } = string.Empty;
    public string? RefId { get; set; }
    public string? Authority { get; set; }
    public DateTime? PaidAt { get; set; }
    public decimal Amount { get; set; }
    public bool CanRetry { get; set; }
}
