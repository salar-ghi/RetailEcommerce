using Application.Services;
using Domain.Enums;

namespace Application.Common;

/// <summary>
/// Centralized storefront shipping cost rules.
/// All persisted Order amounts use canonical IRR (1 Toman = 10 Rials via FinanceMoney).
/// - Standard / Post (پست معمولی): 180,000 Toman = 1,800,000 IRR
/// - Tipax (پست تیپاکس): 210,000 Toman = 2,100,000 IRR
/// - Free shipping when order subtotal (after discounts) >= 10,000,000 Toman = 100,000,000 IRR
/// </summary>
public static class ShippingCalculator
{
    public const decimal StandardShippingToman = 180_000m;
    public const decimal TipaxShippingToman = 210_000m;
    public const decimal FreeShippingThresholdToman = 10_000_000m;

    public const decimal StandardShippingIrr = StandardShippingToman * FinanceMoney.RialsPerToman; // 1,800,000 IRR
    public const decimal TipaxShippingIrr = TipaxShippingToman * FinanceMoney.RialsPerToman;       // 2,100,000 IRR
    public const decimal FreeShippingThresholdIrr = FreeShippingThresholdToman * FinanceMoney.RialsPerToman; // 100,000,000 IRR

    public static string? NormalizeMethod(string? shippingMethod)
    {
        if (string.IsNullOrWhiteSpace(shippingMethod))
            return null;

        var normalized = shippingMethod.Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        return normalized switch
        {
            "standard" or "post" or "normal" or "regular" or "پست_معمولی" or "پست" => "standard",
            "tipax" or "express" or "پست_تیپاکس" or "تیپاکس" => "tipax",
            _ => throw new ArgumentException($"Unsupported shipping method '{shippingMethod}'. Supported values: 'standard', 'post', 'tipax'.")
        };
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
            if (netSubtotalIrr >= FreeShippingThresholdIrr)
                return 0m;

            var rate = normalizedMethod == "tipax" ? TipaxShippingIrr : StandardShippingIrr;
            return FinanceMoney.Normalize(rate, FinanceMoney.CanonicalCurrency);
        }

        if (enforceFreeThresholdWithoutMethod && netSubtotalIrr >= FreeShippingThresholdIrr)
            return 0m;

        return FinanceMoney.Normalize(fallbackRequestedShippingAmountIrr, FinanceMoney.CanonicalCurrency);
    }
}
