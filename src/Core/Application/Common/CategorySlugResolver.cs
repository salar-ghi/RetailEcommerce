namespace Application.Common;

public sealed record CategoryLookupItem(
    int Id,
    string Name,
    string? Description,
    int? ParentId,
    string? ImageUrl,
    DateTime CreatedTime);

public static class CategorySlugResolver
{
    private static readonly IReadOnlyList<string[]> AliasGroups = new List<string[]>
    {
        new[] { "electronics", "digital", "digital-goods", "digital goods", "کالای دیجیتال", "دیجیتال", "الکترونیک" },
        new[] { "mobile", "mobiles", "smartphone", "smartphones", "phone", "phones", "موبایل", "گوشی موبایل", "گوشی" },
        new[] { "laptop", "laptops", "computer", "computers", "کامپیوتر و لپ‌تاپ", "لپ‌تاپ و الترابوک", "لپ‌تاپ", "لپ تاپ", "کامپیوتر" },
        new[] { "perfume", "perfumes", "fragrance", "fragrances", "cologne", "عطر و ادکلن", "عطر", "ادکلن" },
        new[] { "beauty", "cosmetics", "makeup", "آرایشی و بهداشتی", "زیبایی", "آرایشی", "بهداشتی" },
        new[] { "skincare", "skin-care", "skin_care", "skin care", "مراقبت از پوست", "مراقبت پوست", "پوست" },
        new[] { "coffee", "قهوه", "قهوه و نوشیدنی" },
        new[] { "sports", "sport", "travel", "ورزش و سفر", "ورزش" }
    };

    public static string ToSlug(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var normalized = NormalizeToken(name);
        return normalized.Replace(' ', '-');
    }

    public static (CategoryLookupItem? MatchedCategory, HashSet<int> CategoryIds) Resolve(
        IReadOnlyList<CategoryLookupItem> allCategories,
        string? slugOrName)
    {
        var categoryIds = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(slugOrName) || allCategories.Count == 0)
        {
            return (null, categoryIds);
        }

        var decoded = TryUnescape(slugOrName).Trim();
        if (string.IsNullOrWhiteSpace(decoded))
        {
            return (null, categoryIds);
        }

        // 0. Numeric CategoryId match (e.g. "12")
        CategoryLookupItem? matchedCategory = null;
        if (int.TryParse(decoded, out var numericId) && numericId > 0)
        {
            matchedCategory = allCategories.FirstOrDefault(c => c.Id == numericId);
        }

        var normalizedInput = NormalizeToken(decoded);
        var inputSlug = ToSlug(decoded);
        var aliases = GetAliasesFor(normalizedInput);

        // 1. Exact slug or exact name match (raw or normalized)
        matchedCategory ??= allCategories.FirstOrDefault(c =>
            string.Equals(c.Name?.Trim(), decoded, StringComparison.OrdinalIgnoreCase))
            ?? allCategories.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(c.Name) &&
                string.Equals(ToSlug(c.Name), inputSlug, StringComparison.OrdinalIgnoreCase))
            ?? allCategories.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(c.Name) &&
                string.Equals(NormalizeToken(c.Name), normalizedInput, StringComparison.OrdinalIgnoreCase));

        // 2. Exact match against known slug <-> Persian/English aliases (prefer root/parent category first)
        if (matchedCategory == null && aliases.Count > 0)
        {
            matchedCategory = allCategories
                .Where(c => !string.IsNullOrWhiteSpace(c.Name) &&
                            aliases.Contains(NormalizeToken(c.Name)))
                .OrderBy(c => c.ParentId.HasValue ? 1 : 0)
                .ThenBy(c => c.Id)
                .FirstOrDefault();
        }

        // 3. Partial contains match against input or alias keywords
        if (matchedCategory == null)
        {
            matchedCategory = allCategories
                .Where(c => !string.IsNullOrWhiteSpace(c.Name) && MatchesInputOrAliases(c.Name, decoded, normalizedInput, aliases))
                .OrderBy(c => c.ParentId.HasValue ? 1 : 0)
                .ThenBy(c => c.Id)
                .FirstOrDefault();
        }

        if (matchedCategory != null)
        {
            CollectDescendants(allCategories, matchedCategory.Id, categoryIds);
            return (matchedCategory, categoryIds);
        }

        return (null, categoryIds);
    }

    public static HashSet<int> CollectDescendantIds(
        IReadOnlyList<CategoryLookupItem> allCategories,
        int rootCategoryId)
    {
        var categoryIds = new HashSet<int>();
        if (!allCategories.Any(c => c.Id == rootCategoryId))
        {
            return categoryIds;
        }

        CollectDescendants(allCategories, rootCategoryId, categoryIds);
        return categoryIds;
    }

    private static void CollectDescendants(
        IReadOnlyList<CategoryLookupItem> allCategories,
        int rootId,
        HashSet<int> categoryIds)
    {
        if (!categoryIds.Add(rootId))
        {
            return;
        }

        var queue = new Queue<int>();
        queue.Enqueue(rootId);

        while (queue.Count > 0)
        {
            var parentId = queue.Dequeue();
            foreach (var child in allCategories.Where(c => c.ParentId == parentId))
            {
                if (categoryIds.Add(child.Id))
                {
                    queue.Enqueue(child.Id);
                }
            }
        }
    }

    private static bool MatchesInputOrAliases(
        string categoryName,
        string rawInput,
        string normalizedInput,
        HashSet<string> aliases)
    {
        if (categoryName.Contains(rawInput, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalizedName = NormalizeToken(categoryName);
        if (normalizedName.Contains(normalizedInput, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var alias in aliases)
        {
            if (normalizedName.Contains(alias, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<string> GetAliasesFor(string normalizedInput)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in AliasGroups)
        {
            var normalizedGroup = group.Select(NormalizeToken).ToArray();
            if (normalizedGroup.Any(token =>
                string.Equals(token, normalizedInput, StringComparison.OrdinalIgnoreCase) ||
                normalizedInput.Contains(token, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var token in normalizedGroup)
                {
                    result.Add(token);
                }
            }
        }

        return result;
    }

    private static string NormalizeToken(string value)
    {
        var trimmed = value.Trim()
            .Replace('\u200c', ' ') // Persian ZWNJ -> space
            .Replace('\u064a', '\u06cc') // Arabic Yeh -> Persian Yeh
            .Replace('\u0643', '\u06a9') // Arabic Kaf -> Persian Kaf
            .Replace('-', ' ')
            .Replace('_', ' ');

        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts).ToLowerInvariant();
    }

    private static string TryUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch
        {
            return value;
        }
    }
}
