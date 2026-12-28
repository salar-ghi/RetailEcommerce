using Application.Services;
using Domain.Enums;

namespace Application.Common;

/// <summary>
/// Centralized storefront shipping cost rules.
/// All persisted Order amounts use canonical IRR (1 Toman = 10 Rials via FinanceMoney).
/// - Standard / Post (پست): 220,000 Toman = 2,200,000 IRR
/// - Tipax (تیپاکس): Freight Collect / Cash on Delivery (پس‌کرایه) => 0 IRR added to online payment
/// - Free shipping when order subtotal (after discounts) >= 15,000,000 Toman = 150,000,000 IRR
/// </summary>
public static class ShippingCalculator
{
    public const decimal StandardShippingToman = 220_000m;
    public const decimal TipaxShippingToman = 0m;
    public const decimal FreeShippingThresholdToman = 15_000_000m;

    public const decimal StandardShippingIrr = StandardShippingToman * FinanceMoney.RialsPerToman; // 2,200,000 IRR
    public const decimal TipaxShippingIrr = TipaxShippingToman * FinanceMoney.RialsPerToman;       // 0 IRR (پس‌کرایه)
    public const decimal FreeShippingThresholdIrr = FreeShippingThresholdToman * FinanceMoney.RialsPerToman; // 150,000,000 IRR

    public static string? NormalizeMethod(string? shippingMethod)
    {
        if (string.IsNullOrWhiteSpace(shippingMethod))
            return null;

        var normalized = NormalizeToken(shippingMethod);
        return normalized switch
        {
            "standard" or "post" or "normal" or "regular" or "پست_معمولی" or "پست" or "پست_پیشتاز" => "standard",
            "tipax" or "express" or "پست_تیپاکس" or "تیپاکس" or "پس_کرایه" or "freight_collect" => "tipax",
            _ => throw new ArgumentException($"Unsupported shipping method '{shippingMethod}'. Supported values: 'standard', 'post', 'tipax'.")
        };
    }

    public static bool IsFreightCollect(string? method)
    {
        if (string.IsNullOrWhiteSpace(method))
            return false;

        var normalized = NormalizeToken(method);
        return normalized is "tipax" or "express" or "پست_تیپاکس" or "تیپاکس" or "پس_کرایه" or "freight_collect";
    }

    public static decimal CalculateShippingAmount(
        string? shippingMethod,
        decimal netSubtotalIrr,
        decimal fallbackRequestedShippingAmountIrr = 0m,
        bool enforceFreeThresholdWithoutMethod = false)
    {
        if (fallbackRequestedShippingAmountIrr < 0m)
            throw new ArgumentException("Shipping amount cannot be negative.");

        var normalizedMethod = NormalizeMethod(shippingMethod);
        if (normalizedMethod != null)
        {
            if (IsFreightCollect(normalizedMethod))
                return 0m;

            if (netSubtotalIrr >= FreeShippingThresholdIrr)
                return 0m;

            return FinanceMoney.Normalize(StandardShippingIrr, FinanceMoney.CanonicalCurrency);
        }

        if (enforceFreeThresholdWithoutMethod && netSubtotalIrr >= FreeShippingThresholdIrr)
            return 0m;

        return FinanceMoney.Normalize(fallbackRequestedShippingAmountIrr, FinanceMoney.CanonicalCurrency);
    }

    private static string NormalizeToken(string shippingMethod) =>
        TextNormalizationHelper.NormalizePersianLetters(shippingMethod)
            .ToLowerInvariant()
            .Replace('\u200c', '_')
            .Replace('-', '_')
            .Replace(' ', '_');
}
