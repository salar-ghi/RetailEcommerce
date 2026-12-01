namespace Application.Common;

public static class ProductContentBlockHelper
{
    private const int DefaultSummaryMaxLength = 160;

    /// <summary>
    /// Normalizes block type identifiers from admin-panel editors (including common aliases
    /// like title/header -> heading and text/body -> paragraph).
    /// </summary>
    public static string NormalizeBlockType(string? rawType)
    {
        var normalized = rawType?.Trim().Replace("-", "_").Replace(" ", "_").ToLowerInvariant();
        return normalized switch
        {
            "heading" or "title" or "header" or "h1" or "h2" or "h3" => "heading",
            "subheading" or "subtitle" or "h4" => "subheading",
            "paragraph" or "text" or "body" or "description" => "paragraph",
            "image" or "img" or "photo" or "picture" => "image",
            "quote" or "blockquote" => "quote",
            "list" or "bullet_list" or "bullets" => "list",
            "callout" or "highlight" or "note" => "callout",
            "divider" or "separator" => "divider",
            _ => throw new InvalidOperationException(
                "Product content block type must be heading, subheading, paragraph, image, quote, list, callout, or divider.")
        };
    }

    /// <summary>
    /// Builds a short, card-friendly plain-text excerpt from ordered product introduction blocks,
    /// falling back to the product's short description when no text blocks exist.
    /// </summary>
    public static string? BuildIntroSummary(
        IEnumerable<ProductContentBlock>? blocks,
        string? fallbackDescription = null,
        int maxLength = DefaultSummaryMaxLength)
    {
        var textSegments = (blocks ?? Enumerable.Empty<ProductContentBlock>())
            .Where(block => !block.IsDeleted && !string.IsNullOrWhiteSpace(block.Text))
            .OrderBy(block => block.SortOrder)
            .ThenBy(block => block.Id)
            .Select(block => CollapseWhitespace(block.Text!))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Take(2)
            .ToList();

        var combined = textSegments.Count > 0
            ? string.Join(" — ", textSegments)
            : CollapseWhitespace(fallbackDescription);

        return Truncate(combined, maxLength);
    }

    public static string? BuildIntroSummaryFromTexts(
        IEnumerable<string?>? orderedTexts,
        string? fallbackDescription = null,
        int maxLength = DefaultSummaryMaxLength)
    {
        var textSegments = (orderedTexts ?? Enumerable.Empty<string?>())
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => CollapseWhitespace(text!))
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .Take(2)
            .ToList();

        var combined = textSegments.Count > 0
            ? string.Join(" — ", textSegments)
            : CollapseWhitespace(fallbackDescription);

        return Truncate(combined, maxLength);
    }

    private static string? CollapseWhitespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? string.Join(' ', parts) : null;
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (maxLength <= 0 || value.Length <= maxLength)
            return value;

        return value[..Math.Max(1, maxLength - 1)].TrimEnd() + "…";
    }
}
