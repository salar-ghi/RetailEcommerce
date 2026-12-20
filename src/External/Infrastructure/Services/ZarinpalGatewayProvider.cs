using System.Net.Http.Json;
using System.Text.Json;
using Application.Configuration;
using Application.DTOs;
using Application.Interfaces;
using Application.Services;
using Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

/// <summary>
/// Zarinpal v4 payment gateway provider supporting both Sandbox and Production environments.
/// Explicitly converts canonical IRR amounts to the configured gateway currency (IRR or IRT) via <see cref="FinanceMoney"/>.
/// </summary>
public sealed class ZarinpalGatewayProvider : IPaymentGatewayProvider
{
    public const string HttpClientName = "ZarinpalGateway";
    public const string ProviderName = "zarinpal";

    private const string SandboxApiBase = "https://sandbox.zarinpal.com/pg/v4/payment/";
    private const string SandboxStartPayBase = "https://sandbox.zarinpal.com/pg/StartPay/";
    private const string ProductionApiBase = "https://payment.zarinpal.com/pg/v4/payment/";
    private const string ProductionStartPayBase = "https://www.zarinpal.com/pg/StartPay/";

    private readonly HttpClient _httpClient;
    private readonly ZarinpalOptions _options;
    private readonly ILogger<ZarinpalGatewayProvider>? _logger;

    public ZarinpalGatewayProvider(
        HttpClient httpClient,
        IOptions<PaymentGatewaysOptions> options,
        ILogger<ZarinpalGatewayProvider>? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options?.Value?.Zarinpal ?? throw new ArgumentNullException(nameof(options));
        _logger = logger;
    }

    public string ProviderKey => ProviderName;
    public PaymentProvider Provider => PaymentProvider.Zarinpal;

    public string ApiBaseUrl => _options.UseSandbox ? SandboxApiBase : ProductionApiBase;
    public string StartPayBaseUrl => _options.UseSandbox ? SandboxStartPayBase : ProductionStartPayBase;

    public static decimal ConvertAmountForGateway(decimal amount, FinanceCurrency sourceCurrency, FinanceCurrency targetCurrency)
    {
        if (amount < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Payment amount cannot be negative.");
        }

        var canonicalIrr = FinanceMoney.ToCanonical(amount, sourceCurrency);
        return targetCurrency switch
        {
            FinanceCurrency.IRR => FinanceMoney.ToRial(canonicalIrr, FinanceCurrency.IRR),
            FinanceCurrency.IRT => canonicalIrr % FinanceMoney.RialsPerToman == 0m
                ? FinanceMoney.ToToman(canonicalIrr, FinanceCurrency.IRR)
                : throw new InvalidOperationException(
                    $"Amount {canonicalIrr} IRR cannot be converted losslessly to IRT (must be an exact multiple of 10 Rials)."),
            _ => throw new InvalidOperationException($"Zarinpal only supports IRR or IRT currency, got '{targetCurrency}'.")
        };
    }

    public async Task<GatewayInitResult> InitiatePaymentAsync(GatewayInitRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(_options.MerchantId))
        {
            return new GatewayInitResult
            {
                Success = false,
                RawCode = "missing_merchant_id",
                ErrorMessage = "Zarinpal MerchantId is not configured."
            };
        }

        var gatewayCurrency = ResolveGatewayCurrency();
        var gatewayAmount = ConvertAmountForGateway(request.Amount, request.Currency, gatewayCurrency);
        if (gatewayAmount <= 0m)
        {
            return new GatewayInitResult
            {
                Success = false,
                RawCode = "invalid_amount",
                ErrorMessage = "Gateway payment amount must be greater than zero."
            };
        }

        var metadata = new Dictionary<string, string>
        {
            ["order_id"] = request.OrderId
        };
        if (!string.IsNullOrWhiteSpace(request.CustomerMobile)) metadata["mobile"] = request.CustomerMobile.Trim();
        if (!string.IsNullOrWhiteSpace(request.CustomerEmail)) metadata["email"] = request.CustomerEmail.Trim();

        var payload = new Dictionary<string, object?>
        {
            ["merchant_id"] = _options.MerchantId.Trim(),
            ["amount"] = checked((long)gatewayAmount),
            ["currency"] = gatewayCurrency == FinanceCurrency.IRT ? "IRT" : "IRR",
            ["callback_url"] = request.CallbackUrl,
            ["description"] = string.IsNullOrWhiteSpace(request.Description) ? $"Order {request.OrderId}" : request.Description.Trim(),
            ["metadata"] = metadata
        };

        try
        {
            using var response = await _httpClient.PostAsJsonAsync($"{ApiBaseUrl}request.json", payload, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseInitResponse(body, response.IsSuccessStatusCode, gatewayCurrency);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger?.LogError(ex, "Zarinpal request initiation failed for order {OrderId}.", request.OrderId);
            return new GatewayInitResult
            {
                Success = false,
                RawCode = "gateway_unreachable",
                ErrorMessage = "Unable to connect to Zarinpal payment gateway."
            };
        }
    }

    public async Task<GatewayVerifyResult> VerifyPaymentAsync(GatewayVerifyRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(_options.MerchantId))
        {
            return new GatewayVerifyResult
            {
                IsVerified = false,
                RawCode = "missing_merchant_id",
                ErrorMessage = "Zarinpal MerchantId is not configured."
            };
        }

        if (string.IsNullOrWhiteSpace(request.Authority))
        {
            return new GatewayVerifyResult
            {
                IsVerified = false,
                RawCode = "missing_authority",
                ErrorMessage = "Payment authority token is required."
            };
        }

        var gatewayCurrency = ResolveGatewayCurrency();
        var gatewayAmount = ConvertAmountForGateway(request.ExpectedAmount, request.Currency, gatewayCurrency);

        var payload = new Dictionary<string, object?>
        {
            ["merchant_id"] = _options.MerchantId.Trim(),
            ["amount"] = checked((long)gatewayAmount),
            ["authority"] = request.Authority.Trim()
        };

        try
        {
            using var response = await _httpClient.PostAsJsonAsync($"{ApiBaseUrl}verify.json", payload, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return ParseVerifyResponse(body, response.IsSuccessStatusCode, gatewayCurrency);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger?.LogError(ex, "Zarinpal verification failed for order {OrderId}, authority {Authority}.", request.OrderId, request.Authority);
            return new GatewayVerifyResult
            {
                IsVerified = false,
                RawCode = "gateway_unreachable",
                ErrorMessage = "Unable to verify payment with Zarinpal gateway."
            };
        }
    }

    private FinanceCurrency ResolveGatewayCurrency()
    {
        var parsed = FinanceMoney.ParseCurrency(_options.Currency, FinanceCurrency.IRR);
        if (parsed is not (FinanceCurrency.IRR or FinanceCurrency.IRT))
        {
            throw new InvalidOperationException($"Unsupported Zarinpal currency '{_options.Currency}'. Expected 'IRR' or 'IRT'.");
        }
        return parsed;
    }

    private GatewayInitResult ParseInitResponse(string jsonBody, bool httpOk, FinanceCurrency gatewayCurrency)
    {
        if (string.IsNullOrWhiteSpace(jsonBody))
        {
            return new GatewayInitResult
            {
                Success = false,
                RawCode = httpOk ? "empty_response" : "http_error",
                ErrorMessage = "Empty response from Zarinpal."
            };
        }

        using var doc = JsonDocument.Parse(jsonBody);
        var root = doc.RootElement;

        // Zarinpal returns "data": [] when an error occurs, or "data": { ... } on success.
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            var code = TryGetInt(data, "code");
            var authority = TryGetString(data, "authority");
            var fee = TryGetDecimal(data, "fee");
            if (code == 100 && !string.IsNullOrWhiteSpace(authority))
            {
                return new GatewayInitResult
                {
                    Success = true,
                    Authority = authority.Trim(),
                    PaymentUrl = $"{StartPayBaseUrl}{Uri.EscapeDataString(authority.Trim())}",
                    Fee = fee.HasValue ? FinanceMoney.ToCanonical(fee.Value, gatewayCurrency) : null,
                    RawCode = "100"
                };
            }

            return new GatewayInitResult
            {
                Success = false,
                RawCode = code?.ToString() ?? "init_failed",
                ErrorMessage = TryGetString(data, "message") ?? "Zarinpal payment initiation failed."
            };
        }

        var (errCode, errMsg) = ExtractError(root);
        return new GatewayInitResult
        {
            Success = false,
            RawCode = errCode ?? (httpOk ? "init_failed" : "http_error"),
            ErrorMessage = errMsg ?? "Zarinpal payment initiation failed."
        };
    }

    private GatewayVerifyResult ParseVerifyResponse(string jsonBody, bool httpOk, FinanceCurrency gatewayCurrency)
    {
        if (string.IsNullOrWhiteSpace(jsonBody))
        {
            return new GatewayVerifyResult
            {
                IsVerified = false,
                RawCode = httpOk ? "empty_response" : "http_error",
                ErrorMessage = "Empty response from Zarinpal verification."
            };
        }

        using var doc = JsonDocument.Parse(jsonBody);
        var root = doc.RootElement;

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            var code = TryGetInt(data, "code");
            var refId = TryGetStringOrNumber(data, "ref_id");
            var cardPan = TryGetString(data, "card_pan");
            var cardHash = TryGetString(data, "card_hash");
            var fee = TryGetDecimal(data, "fee");

            if (code is 100 or 101)
            {
                return new GatewayVerifyResult
                {
                    IsVerified = true,
                    AlreadyVerified = code == 101,
                    RefId = refId,
                    CardPanMasked = cardPan,
                    CardHash = cardHash,
                    Fee = fee.HasValue ? FinanceMoney.ToCanonical(fee.Value, gatewayCurrency) : null,
                    RawCode = code.Value.ToString()
                };
            }

            return new GatewayVerifyResult
            {
                IsVerified = false,
                RawCode = code?.ToString() ?? "verify_failed",
                ErrorMessage = TryGetString(data, "message") ?? "Zarinpal payment verification failed."
            };
        }

        var (errCode, errMsg) = ExtractError(root);
        return new GatewayVerifyResult
        {
            IsVerified = false,
            RawCode = errCode ?? (httpOk ? "verify_failed" : "http_error"),
            ErrorMessage = errMsg ?? "Zarinpal payment verification failed."
        };
    }

    private static (string? Code, string? Message) ExtractError(JsonElement root)
    {
        if (!root.TryGetProperty("errors", out var errors))
        {
            return (null, null);
        }

        if (errors.ValueKind == JsonValueKind.Object)
        {
            return (TryGetStringOrNumber(errors, "code"), TryGetString(errors, "message"));
        }

        return (null, null);
    }

    private static int? TryGetInt(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var i)) return i;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static decimal? TryGetDecimal(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var d)) return d;
        if (el.ValueKind == JsonValueKind.String && decimal.TryParse(el.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var el)) return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }

    private static string? TryGetStringOrNumber(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null
        };
    }
}
