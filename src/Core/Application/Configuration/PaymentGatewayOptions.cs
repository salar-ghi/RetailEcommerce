namespace Application.Configuration;

public sealed class PaymentGatewaysOptions
{
    public const string SectionName = "PaymentGateways";

    public string DefaultProvider { get; set; } = "zarinpal";
    public int ReservationMinutes { get; set; } = 15;
    public int ExpirationCheckIntervalMinutes { get; set; } = 2;
    public ZarinpalOptions Zarinpal { get; set; } = new();
}

public sealed class ZarinpalOptions
{
    public string MerchantId { get; set; } = string.Empty;
    public bool UseSandbox { get; set; } = true;
    public string CallbackBaseUrl { get; set; } = "https://localhost:7001";
    public string FrontendResultUrl { get; set; } = "http://localhost:8080/payment/result";
    /// <summary>Currency sent to Zarinpal v4 ("IRR" or "IRT"). Defaults to canonical "IRR".</summary>
    public string Currency { get; set; } = "IRR";
    public int TimeoutSeconds { get; set; } = 15;
}
