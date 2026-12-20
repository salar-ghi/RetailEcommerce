namespace Application.Services;

public static class FinanceMoney
{
    public const decimal RialsPerToman = 10m;
    public const FinanceCurrency CanonicalCurrency = FinanceCurrency.IRR;

    public static int GetScale(FinanceCurrency currency) =>
        currency is FinanceCurrency.IRR or FinanceCurrency.IRT ? 0 : 2;

    public static decimal Normalize(decimal amount, FinanceCurrency currency)
    {
        if (amount < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Monetary amounts must be non-negative. Use transaction direction for cash flow sign.");
        }

        return decimal.Round(amount, GetScale(currency), MidpointRounding.AwayFromZero);
    }

    public static decimal NormalizeSigned(decimal amount, FinanceCurrency currency)
    {
        return decimal.Round(amount, GetScale(currency), MidpointRounding.AwayFromZero);
    }

    public static decimal ToRial(decimal amount, FinanceCurrency fromCurrency = FinanceCurrency.IRT) =>
        fromCurrency switch
        {
            FinanceCurrency.IRR => NormalizeSigned(amount, FinanceCurrency.IRR),
            FinanceCurrency.IRT => NormalizeSigned(amount * RialsPerToman, FinanceCurrency.IRR),
            _ => throw new InvalidOperationException($"Cannot convert '{fromCurrency}' directly to IRR without an explicit exchange rate.")
        };

    public static decimal ToToman(decimal amount, FinanceCurrency fromCurrency = FinanceCurrency.IRR) =>
        fromCurrency switch
        {
            FinanceCurrency.IRT => NormalizeSigned(amount, FinanceCurrency.IRT),
            FinanceCurrency.IRR => NormalizeSigned(amount / RialsPerToman, FinanceCurrency.IRT),
            _ => throw new InvalidOperationException($"Cannot convert '{fromCurrency}' directly to IRT without an explicit exchange rate.")
        };

    public static decimal ToCanonical(decimal amount, FinanceCurrency fromCurrency) =>
        fromCurrency switch
        {
            FinanceCurrency.IRR => NormalizeSigned(amount, FinanceCurrency.IRR),
            FinanceCurrency.IRT => ToRial(amount, FinanceCurrency.IRT),
            _ => throw new InvalidOperationException($"Currency '{fromCurrency}' requires an explicit exchange rate to convert to canonical ledger currency '{CanonicalCurrency}'.")
        };

    public static FinanceCurrency ParseCurrency(string? currency, FinanceCurrency fallback = FinanceCurrency.IRR)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            return fallback;
        }

        return currency.Trim().ToUpperInvariant() switch
        {
            "IRR" or "RIAL" or "RLS" or "ریال" => FinanceCurrency.IRR,
            "IRT" or "TOMAN" or "TMN" or "تومان" => FinanceCurrency.IRT,
            "USD" => FinanceCurrency.USD,
            "EUR" => FinanceCurrency.EUR,
            _ => Enum.TryParse<FinanceCurrency>(currency.Trim(), ignoreCase: true, out var parsed)
                ? parsed
                : throw new ArgumentException($"Unsupported currency '{currency}'.")
        };
    }
}
