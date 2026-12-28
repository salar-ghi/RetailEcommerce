namespace Application.Common;

/// <summary>
/// Shared normalization utilities for Persian/Arabic digits and letter variants.
/// </summary>
public static class TextNormalizationHelper
{
    public static string NormalizeDigits(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        var trimmed = input.Trim();
        var hasNonAsciiDigit = false;
        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if ((ch >= '\u06F0' && ch <= '\u06F9') || (ch >= '\u0660' && ch <= '\u0669'))
            {
                hasNonAsciiDigit = true;
                break;
            }
        }

        if (!hasNonAsciiDigit)
            return trimmed;

        return string.Create(trimmed.Length, trimmed, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var ch = source[i];
                span[i] = ch switch
                {
                    >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                    >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                    _ => ch
                };
            }
        });
    }

    public static string NormalizePersianLetters(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return string.Empty;

        return input.Trim()
            .Replace('\u064a', '\u06cc') // Arabic Yeh -> Persian Yeh
            .Replace('\u0643', '\u06a9'); // Arabic Kaf -> Persian Kaf
    }
}
