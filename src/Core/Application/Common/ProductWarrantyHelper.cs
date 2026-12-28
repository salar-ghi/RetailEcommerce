using System.Globalization;

namespace Application.Common;

/// <summary>
/// Formats storefront warranty labels consistently across product cards, details, and search results.
/// </summary>
public static class ProductWarrantyHelper
{
    public static string? BuildWarrantyLabel(string? warrantyName, int? warrantyDurationMonths)
    {
        var trimmedName = string.IsNullOrWhiteSpace(warrantyName) ? null : warrantyName.Trim();
        var months = warrantyDurationMonths is > 0 ? warrantyDurationMonths : null;

        if (trimmedName != null && months.HasValue)
        {
            var monthsText = months.Value.ToString(CultureInfo.InvariantCulture);
            var normalizedNameDigits = TextNormalizationHelper.NormalizeDigits(trimmedName);
            if (normalizedNameDigits.Contains(monthsText, StringComparison.Ordinal))
            {
                return trimmedName;
            }

            var body = StripLeadingWarrantyWord(trimmedName);
            return string.IsNullOrWhiteSpace(body)
                ? $"گارانتی {monthsText} ماهه"
                : $"گارانتی {monthsText} ماهه {body}";
        }

        if (trimmedName != null)
        {
            return trimmedName;
        }

        if (months.HasValue)
        {
            return $"گارانتی {months.Value.ToString(CultureInfo.InvariantCulture)} ماهه";
        }

        return null;
    }

    private static string StripLeadingWarrantyWord(string value)
    {
        const string prefix = "گارانتی";
        if (!value.StartsWith(prefix, StringComparison.Ordinal))
        {
            return value;
        }

        return value[prefix.Length..].TrimStart(' ', '\u200c', '-', ':', 'ـ');
    }
}
