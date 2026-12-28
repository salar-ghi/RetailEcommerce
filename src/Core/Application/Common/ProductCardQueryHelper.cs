using System.Collections.Concurrent;
using System.Reflection;

namespace Application.Common;

public static class ProductCardQueryHelper
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int DefaultLowStockThreshold = 10;
    public const int DefaultThumbnailSize = 400;
    private const int NewProductDaysWindow = 14;

    public static (int Page, int PageSize) NormalizePagination(int? page, int? pageSize)
    {
        var normalizedPage = page is > 0 ? page.Value : DefaultPage;
        var normalizedPageSize = pageSize is > 0
            ? Math.Clamp(pageSize.Value, 1, MaxPageSize)
            : DefaultPageSize;

        return (normalizedPage, normalizedPageSize);
    }

    public static IQueryable<Product> ApplySearchFilter(IQueryable<Product> query, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return query;
        }

        var term = search.Trim();
        if (IsInMemoryQueryProvider(query))
        {
            return query.Where(p =>
                (p.Name != null && p.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                (p.Brand != null && p.Brand.Name != null && p.Brand.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                (p.Category != null && p.Category.Name != null && p.Category.Name.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        return query.Where(p =>
            (p.Name != null && p.Name.Contains(term)) ||
            (p.Brand != null && p.Brand.Name != null && p.Brand.Name.Contains(term)) ||
            (p.Category != null && p.Category.Name != null && p.Category.Name.Contains(term)));
    }

    private static readonly ConcurrentDictionary<Type, FieldInfo?> QueryCompilerFieldCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo?> DatabaseFieldCache = new();

    internal static bool IsInMemoryQueryProvider<T>(IQueryable<T> query)
    {
        if (query is EnumerableQuery)
        {
            return true;
        }

        var provider = query.Provider;
        if (provider == null)
        {
            return false;
        }

        var providerType = provider.GetType();
        var providerName = providerType.FullName;
        if (!string.IsNullOrEmpty(providerName) &&
            providerName.Contains("InMemory", StringComparison.Ordinal))
        {
            return true;
        }

        var compilerField = QueryCompilerFieldCache.GetOrAdd(
            providerType,
            static t => t.GetField("_queryCompiler", BindingFlags.Instance | BindingFlags.NonPublic));
        if (compilerField?.GetValue(provider) is { } queryCompiler)
        {
            var databaseField = DatabaseFieldCache.GetOrAdd(
                queryCompiler.GetType(),
                static t => t.GetField("_database", BindingFlags.Instance | BindingFlags.NonPublic));
            if (databaseField?.GetValue(queryCompiler) is { } database)
            {
                var databaseTypeName = database.GetType().FullName;
                return !string.IsNullOrEmpty(databaseTypeName) &&
                       databaseTypeName.Contains("InMemory", StringComparison.Ordinal);
            }
        }

        return false;
    }

    public static IQueryable<Product> ApplyInStockFilter(IQueryable<Product> query, bool? inStock)
    {
        if (!inStock.HasValue)
        {
            return query;
        }

        if (inStock.Value)
        {
            return query.Where(p =>
                p.Availability == ProductAvailability.Available &&
                ((p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0)) > 0
                 || !p.Batches.Any(b => !b.IsDeleted && b.Quantity > 0)));
        }

        return query.Where(p =>
            p.Availability != ProductAvailability.Available ||
            ((p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0)) <= 0
             && p.Batches.Any(b => !b.IsDeleted && b.Quantity > 0)));
    }

    public static IQueryable<Product> ApplyStockHealthFilter(IQueryable<Product> query, string? stockHealth)
    {
        var normalized = stockHealth?.Trim().ToLowerInvariant();
        if (normalized == "out")
        {
            return query.Where(p =>
                p.Availability == ProductAvailability.OutOfStock ||
                (p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0)) <= 0);
        }

        if (normalized == "low")
        {
            return query.Where(p =>
                p.Availability != ProductAvailability.OutOfStock &&
                (p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0)) > 0 &&
                (p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0)) <=
                (p.Stocks.Where(st => !st.IsDeleted && st.ReorderThreshold > 0).Select(st => (int?)st.ReorderThreshold).Max() ?? DefaultLowStockThreshold));
        }

        return query;
    }

    public static async Task<(int LowStockCount, int OutOfStockCount)> ComputeStockHealthCountsAsync(
        IQueryable<Product> query,
        CancellationToken cancellationToken = default)
    {
        var snapshots = await query
            .AsNoTracking()
            .Select(p => new
            {
                p.Availability,
                StockQty = p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0),
                Threshold = p.Stocks.Where(st => !st.IsDeleted && st.ReorderThreshold > 0).Select(st => (int?)st.ReorderThreshold).Max() ?? DefaultLowStockThreshold
            })
            .ToListAsync(cancellationToken);

        var outCount = 0;
        var lowCount = 0;
        foreach (var row in snapshots)
        {
            if (row.Availability == ProductAvailability.OutOfStock || row.StockQty <= 0)
            {
                outCount++;
            }
            else if (row.StockQty <= row.Threshold)
            {
                lowCount++;
            }
        }

        return (lowCount, outCount);
    }

    public static IQueryable<Product> ApplyPriceFilter(
        IQueryable<Product> query,
        decimal? minPrice,
        decimal? maxPrice)
    {
        if (!minPrice.HasValue && !maxPrice.HasValue)
        {
            return query;
        }

        var projected = ProjectWithEffectivePrice(query);
        if (minPrice.HasValue)
        {
            projected = projected.Where(x => x.EffectivePrice >= minPrice.Value);
        }

        if (maxPrice.HasValue)
        {
            projected = projected.Where(x => x.EffectivePrice <= maxPrice.Value);
        }

        return projected.Select(x => x.Product);
    }

    private sealed class ProductWithEffectivePrice
    {
        public Product Product { get; set; } = null!;
        public decimal EffectivePrice { get; set; }
    }

    private static IQueryable<ProductWithEffectivePrice> ProjectWithEffectivePrice(IQueryable<Product> query) =>
        query.Select(p => new ProductWithEffectivePrice
        {
            Product = p,
            EffectivePrice = p.PricingStrategy == "latest" || p.PricingStrategy == "lifo"
                ? (p.Batches
                    .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                    .OrderByDescending(b => b.EffectiveDate)
                    .ThenByDescending(b => b.CreatedTime)
                    .ThenByDescending(b => b.Id)
                    .Select(b => (decimal?)b.SellingPrice)
                    .FirstOrDefault()
                  ?? p.Batches
                    .Where(b => !b.IsDeleted)
                    .OrderByDescending(b => b.EffectiveDate)
                    .ThenByDescending(b => b.CreatedTime)
                    .ThenByDescending(b => b.Id)
                    .Select(b => (decimal?)b.SellingPrice)
                    .FirstOrDefault()
                  ?? 0m)
                : p.PricingStrategy == "highest"
                    ? (p.Batches
                        .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                        .Select(b => (decimal?)b.SellingPrice)
                        .Max()
                      ?? p.Batches
                        .Where(b => !b.IsDeleted)
                        .Select(b => (decimal?)b.SellingPrice)
                        .Max()
                      ?? 0m)
                    : p.PricingStrategy == "lowest"
                        ? (p.Batches
                            .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                            .Select(b => (decimal?)b.SellingPrice)
                            .Min()
                          ?? p.Batches
                            .Where(b => !b.IsDeleted)
                            .Select(b => (decimal?)b.SellingPrice)
                            .Min()
                          ?? 0m)
                        : p.PricingStrategy == "average"
                            ? ((p.Batches
                                .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                                .Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0) > 0
                                ? (p.Batches
                                    .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                                    .Sum(b => (decimal?)(b.SellingPrice * (b.Quantity - b.SoldQuantity))) ?? 0m)
                                  / (p.Batches
                                    .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                                    .Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 1)
                                : (p.Batches
                                    .Where(b => !b.IsDeleted)
                                    .Select(b => (decimal?)b.SellingPrice)
                                    .Average() ?? 0m))
                            : (p.Batches
                                .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                                .OrderBy(b => b.EffectiveDate)
                                .ThenBy(b => b.CreatedTime)
                                .ThenBy(b => b.Id)
                                .Select(b => (decimal?)b.SellingPrice)
                                .FirstOrDefault()
                              ?? p.Batches
                                .Where(b => !b.IsDeleted)
                                .OrderBy(b => b.EffectiveDate)
                                .ThenBy(b => b.CreatedTime)
                                .ThenBy(b => b.Id)
                                .Select(b => (decimal?)b.SellingPrice)
                                .FirstOrDefault()
                              ?? 0m)
        });

    public static IQueryable<Product> ApplySort(IQueryable<Product> query, string? sort)
    {
        var normalizedSort = sort?.Trim().ToLowerInvariant();

        return normalizedSort switch
        {
            "name_asc" => query
                .OrderBy(p => p.Name)
                .ThenByDescending(p => p.Id),

            "name_desc" => query
                .OrderByDescending(p => p.Name)
                .ThenByDescending(p => p.Id),

            "stock_asc" => query
                .OrderBy(p => p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0))
                .ThenByDescending(p => p.Id),

            "stock_desc" => query
                .OrderByDescending(p => p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0))
                .ThenByDescending(p => p.Id),

            "price_asc" => ProjectWithEffectivePrice(query)
                .OrderBy(x => x.EffectivePrice)
                .ThenByDescending(x => x.Product.Id)
                .Select(x => x.Product),

            "price_desc" => ProjectWithEffectivePrice(query)
                .OrderByDescending(x => x.EffectivePrice)
                .ThenByDescending(x => x.Product.Id)
                .Select(x => x.Product),

            "rating" or "rating_desc" => query
                .OrderByDescending(p => p.Reviews
                    .Where(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved)
                    .Select(r => (double?)r.Rating)
                    .Average() ?? 0.0)
                .ThenByDescending(p => p.Reviews.Count(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved))
                .ThenByDescending(p => p.Id),

            _ => query
                .OrderByDescending(p => p.CreatedTime)
                .ThenByDescending(p => p.Id)
        };
    }

    public static async Task<List<ProductCardDto>> ProjectToProductCardsAsync(
        IQueryable<Product> query,
        IImageHelper imageHelper,
        DateTime? utcNow = null,
        bool includeContentBlocks = false,
        bool includeIntroSummary = false)
    {
        var newCutoff = (utcNow ?? DateTime.UtcNow).AddDays(-NewProductDaysWindow);

        if (!includeContentBlocks)
        {
            return await ProjectToLeanProductCardsAsync(query, imageHelper, newCutoff, includeIntroSummary);
        }

        var rows = await query
            .AsNoTracking()
            .Select(p => new
            {
                Id = (int)p.Id,
                p.Name,
                BrandName = p.Brand != null ? p.Brand.Name : null,
                p.CategoryId,
                CategoryName = p.Category != null ? p.Category.Name : string.Empty,
                CoverImage = p.Images
                    .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(i => i.IsPrimary)
                    .ThenBy(i => i.Id)
                    .Select(i => i.ImageUrl)
                    .FirstOrDefault(),
                p.PricingStrategy,
                p.WarrantyName,
                p.WarrantyDurationMonths,
                Batches = p.Batches
                    .Where(b => !b.IsDeleted)
                    .Select(b => new ProductBatchPriceSnapshot(
                        b.Id,
                        b.SellingPrice,
                        b.CostPrice,
                        b.EffectiveDate,
                        b.CreatedTime,
                        b.Quantity,
                        b.SoldQuantity,
                        b.IsDeleted))
                    .ToList(),
                ContentBlocks = p.ContentBlocks
                    .Where(block => !block.IsDeleted)
                    .OrderBy(block => block.SortOrder)
                    .ThenBy(block => block.Id)
                    .Select(block => new
                    {
                        block.Id,
                        block.ClientId,
                        block.Type,
                        block.Text,
                        block.ImageUrl,
                        block.Caption,
                        block.SortOrder
                    })
                    .ToList(),
                Rating = p.Reviews
                    .Where(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved)
                    .Select(r => (decimal?)r.Rating)
                    .Average() ?? 0m,
                ReviewCount = p.Reviews.Count(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved),
                StockQuantity = p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0),
                AvailabilityEnum = p.Availability,
                HasStockTrackedBatches = p.Batches.Any(b => !b.IsDeleted && b.Quantity > 0),
                Availability = p.Availability == ProductAvailability.Available ? "available"
                    : p.Availability == ProductAvailability.Unavailable ? "unavailable"
                    : p.Availability == ProductAvailability.Discontinued ? "discontinued"
                    : p.Availability == ProductAvailability.OutOfStock ? "outofstock"
                    : "draft",
                IsNew = p.CreatedTime >= newCutoff,
                CreatedAt = p.CreatedTime
            })
            .ToListAsync();

        var cards = new List<ProductCardDto>(rows.Count);
        foreach (var row in rows)
        {
            var normalizedStrategy = ProductPricingCalculator.NormalizeStrategy(row.PricingStrategy);
            var resolvedDiscount = ProductPricingCalculator.ResolveDiscount(normalizedStrategy, row.Batches);
            var resolvedPrice = ProductPricingCalculator.ResolveDisplayPrice(normalizedStrategy, row.Batches);

            decimal price;
            decimal? discountPrice = null;
            int? discountPercentage = null;

            if (resolvedDiscount is not null)
            {
                price = Math.Round(resolvedDiscount.OriginalPrice, 2, MidpointRounding.AwayFromZero);
                discountPrice = Math.Round(resolvedDiscount.DiscountPrice, 2, MidpointRounding.AwayFromZero);
                discountPercentage = resolvedDiscount.Percentage;
            }
            else
            {
                price = Math.Round(resolvedPrice, 2, MidpointRounding.AwayFromZero);
            }

            List<ProductContentBlockDto>? blocks = null;
            string? introSummary = null;
            if (row.ContentBlocks.Count > 0)
            {
                blocks = row.ContentBlocks
                    .Select(block => new ProductContentBlockDto
                    {
                        Id = string.IsNullOrWhiteSpace(block.ClientId) ? block.Id.ToString() : block.ClientId,
                        Type = block.Type,
                        Text = block.Text,
                        Image = NormalizeStoredPath(block.ImageUrl, imageHelper),
                        Caption = block.Caption,
                        SortOrder = block.SortOrder
                    })
                    .ToList();

                introSummary = ProductContentBlockHelper.BuildIntroSummaryFromTexts(
                    blocks.Select(block => block.Text));
            }

            var thumbUrl = await ResolveThumbnailUrlAsync(row.CoverImage, imageHelper);

            cards.Add(new ProductCardDto
            {
                Id = row.Id,
                Name = row.Name,
                BrandName = row.BrandName,
                CategoryId = row.CategoryId,
                CategoryName = row.CategoryName,
                CoverImage = thumbUrl,
                ThumbnailUrl = thumbUrl,
                Price = price,
                DiscountPrice = discountPrice,
                DiscountPercentage = discountPercentage,
                PricingStrategy = normalizedStrategy,
                WarrantyName = row.WarrantyName,
                WarrantyDurationMonths = row.WarrantyDurationMonths,
                WarrantyLabel = ProductWarrantyHelper.BuildWarrantyLabel(row.WarrantyName, row.WarrantyDurationMonths),
                Rating = Math.Round(row.Rating, 2, MidpointRounding.AwayFromZero),
                ReviewCount = row.ReviewCount,
                StockQuantity = row.StockQuantity,
                IsInStock = ProductStockHelper.ComputeIsInStock(
                    row.AvailabilityEnum,
                    row.StockQuantity,
                    row.HasStockTrackedBatches),
                Availability = row.Availability,
                IsNew = row.IsNew,
                CreatedAt = row.CreatedAt,
                HasIntroduction = blocks is { Count: > 0 },
                IntroSummary = introSummary,
                ContentBlocks = blocks
            });
        }

        return cards;
    }

    /// <summary>
    /// Lean catalog card projection: never loads ContentBlocks rows, attribute values,
    /// or full batch history. Resolves the single active batch price/cost (or aggregate
    /// weighted average) directly in SQL.
    /// </summary>
    private static async Task<List<ProductCardDto>> ProjectToLeanProductCardsAsync(
        IQueryable<Product> query,
        IImageHelper imageHelper,
        DateTime newCutoff,
        bool includeIntroSummary = false)
    {
        var rows = await query
            .AsNoTracking()
            .Select(p => new
            {
                Id = (int)p.Id,
                p.Name,
                BrandName = p.Brand != null ? p.Brand.Name : null,
                p.CategoryId,
                CategoryName = p.Category != null ? p.Category.Name : string.Empty,
                CoverImage = p.Images
                    .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(i => i.IsPrimary)
                    .ThenBy(i => i.Id)
                    .Select(i => i.ImageUrl)
                    .FirstOrDefault(),
                p.PricingStrategy,
                p.WarrantyName,
                p.WarrantyDurationMonths,
                FifoBatch = p.Batches
                    .Where(b => !b.IsDeleted)
                    .OrderByDescending(b => b.Quantity - b.SoldQuantity > 0 ? 1 : 0)
                    .ThenByDescending(b => b.SellingPrice > 0 ? 1 : 0)
                    .ThenBy(b => b.EffectiveDate)
                    .ThenBy(b => b.CreatedTime)
                    .ThenBy(b => b.Id)
                    .Select(b => new { b.SellingPrice, b.CostPrice })
                    .FirstOrDefault(),
                LatestBatch = p.Batches
                    .Where(b => !b.IsDeleted)
                    .OrderByDescending(b => b.Quantity - b.SoldQuantity > 0 ? 1 : 0)
                    .ThenByDescending(b => b.SellingPrice > 0 ? 1 : 0)
                    .ThenByDescending(b => b.EffectiveDate)
                    .ThenByDescending(b => b.CreatedTime)
                    .ThenByDescending(b => b.Id)
                    .Select(b => new { b.SellingPrice, b.CostPrice })
                    .FirstOrDefault(),
                HighestBatch = p.Batches
                    .Where(b => !b.IsDeleted)
                    .OrderByDescending(b => b.Quantity - b.SoldQuantity > 0 ? 1 : 0)
                    .ThenByDescending(b => b.SellingPrice > 0 ? 1 : 0)
                    .ThenByDescending(b => b.SellingPrice)
                    .ThenByDescending(b => b.EffectiveDate)
                    .Select(b => new { b.SellingPrice, b.CostPrice })
                    .FirstOrDefault(),
                LowestBatch = p.Batches
                    .Where(b => !b.IsDeleted)
                    .OrderByDescending(b => b.Quantity - b.SoldQuantity > 0 ? 1 : 0)
                    .ThenByDescending(b => b.SellingPrice > 0 ? 1 : 0)
                    .ThenBy(b => b.SellingPrice)
                    .ThenBy(b => b.EffectiveDate)
                    .Select(b => new { b.SellingPrice, b.CostPrice })
                    .FirstOrDefault(),
                AvgRemainingQty = p.Batches
                    .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                    .Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0,
                AvgWeightedSelling = p.Batches
                    .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                    .Sum(b => (decimal?)(b.SellingPrice * (b.Quantity - b.SoldQuantity))) ?? 0m,
                AvgWeightedCost = p.Batches
                    .Where(b => !b.IsDeleted && b.Quantity - b.SoldQuantity > 0 && b.SellingPrice > 0)
                    .Sum(b => (decimal?)(b.CostPrice * (b.Quantity - b.SoldQuantity))) ?? 0m,
                AvgFallbackSelling = p.Batches
                    .Where(b => !b.IsDeleted && b.SellingPrice > 0)
                    .Select(b => (decimal?)b.SellingPrice)
                    .Average() ?? 0m,
                AvgFallbackCost = p.Batches
                    .Where(b => !b.IsDeleted && b.SellingPrice > 0)
                    .Select(b => (decimal?)b.CostPrice)
                    .Average() ?? 0m,
                HasIntroduction = p.ContentBlocks.Any(block => !block.IsDeleted),
                Description = includeIntroSummary ? p.Description : null,
                IntroBlockText = includeIntroSummary
                    ? p.ContentBlocks
                        .Where(block => !block.IsDeleted && block.Text != null && block.Text != "")
                        .OrderBy(block => block.Type == "paragraph" ? 0 : 1)
                        .ThenBy(block => block.SortOrder)
                        .ThenBy(block => block.Id)
                        .Select(block => block.Text)
                        .FirstOrDefault()
                    : null,
                Rating = p.Reviews
                    .Where(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved)
                    .Select(r => (decimal?)r.Rating)
                    .Average() ?? 0m,
                ReviewCount = p.Reviews.Count(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved),
                StockQuantity = p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0),
                AvailabilityEnum = p.Availability,
                HasStockTrackedBatches = p.Batches.Any(b => !b.IsDeleted && b.Quantity > 0),
                Availability = p.Availability == ProductAvailability.Available ? "available"
                    : p.Availability == ProductAvailability.Unavailable ? "unavailable"
                    : p.Availability == ProductAvailability.Discontinued ? "discontinued"
                    : p.Availability == ProductAvailability.OutOfStock ? "outofstock"
                    : "draft",
                IsNew = p.CreatedTime >= newCutoff,
                CreatedAt = p.CreatedTime
            })
            .ToListAsync();

        var cards = new List<ProductCardDto>(rows.Count);
        foreach (var row in rows)
        {
            var normalizedStrategy = ProductPricingCalculator.NormalizeStrategy(row.PricingStrategy);
            decimal sellingPrice;
            decimal costPrice;

            if (normalizedStrategy == ProductPricingCalculator.StrategyAverage)
            {
                if (row.AvgRemainingQty > 0)
                {
                    sellingPrice = Math.Round(row.AvgWeightedSelling / row.AvgRemainingQty, 2, MidpointRounding.AwayFromZero);
                    costPrice = Math.Round(row.AvgWeightedCost / row.AvgRemainingQty, 2, MidpointRounding.AwayFromZero);
                }
                else
                {
                    sellingPrice = Math.Round(row.AvgFallbackSelling, 2, MidpointRounding.AwayFromZero);
                    costPrice = Math.Round(row.AvgFallbackCost, 2, MidpointRounding.AwayFromZero);
                }
            }
            else
            {
                var selected = normalizedStrategy switch
                {
                    ProductPricingCalculator.StrategyLatest or ProductPricingCalculator.StrategyLifo => row.LatestBatch,
                    ProductPricingCalculator.StrategyHighest => row.HighestBatch,
                    ProductPricingCalculator.StrategyLowest => row.LowestBatch,
                    _ => row.FifoBatch
                };

                sellingPrice = Math.Round(selected?.SellingPrice ?? 0m, 2, MidpointRounding.AwayFromZero);
                costPrice = Math.Round(selected?.CostPrice ?? 0m, 2, MidpointRounding.AwayFromZero);
            }

            decimal price = sellingPrice;
            decimal? discountPrice = null;
            int? discountPercentage = null;

            if (costPrice > sellingPrice && sellingPrice > 0m)
            {
                var pct = (int)Math.Round((costPrice - sellingPrice) * 100m / costPrice);
                if (pct > 0)
                {
                    price = Math.Round(costPrice, 2, MidpointRounding.AwayFromZero);
                    discountPrice = sellingPrice;
                    discountPercentage = pct;
                }
            }

            var thumbUrl = await ResolveThumbnailUrlAsync(row.CoverImage, imageHelper);
            var introSummary = includeIntroSummary
                ? ProductContentBlockHelper.BuildIntroSummaryFromTexts(
                    row.IntroBlockText is not null ? new[] { row.IntroBlockText } : null,
                    row.Description)
                : null;

            cards.Add(new ProductCardDto
            {
                Id = row.Id,
                Name = row.Name,
                BrandName = row.BrandName,
                CategoryId = row.CategoryId,
                CategoryName = row.CategoryName,
                CoverImage = thumbUrl,
                ThumbnailUrl = thumbUrl,
                Price = price,
                DiscountPrice = discountPrice,
                DiscountPercentage = discountPercentage,
                PricingStrategy = normalizedStrategy,
                WarrantyName = row.WarrantyName,
                WarrantyDurationMonths = row.WarrantyDurationMonths,
                WarrantyLabel = ProductWarrantyHelper.BuildWarrantyLabel(row.WarrantyName, row.WarrantyDurationMonths),
                Rating = Math.Round(row.Rating, 2, MidpointRounding.AwayFromZero),
                ReviewCount = row.ReviewCount,
                StockQuantity = row.StockQuantity,
                IsInStock = ProductStockHelper.ComputeIsInStock(
                    row.AvailabilityEnum,
                    row.StockQuantity,
                    row.HasStockTrackedBatches),
                Availability = row.Availability,
                IsNew = row.IsNew,
                CreatedAt = row.CreatedAt,
                HasIntroduction = row.HasIntroduction,
                IntroSummary = introSummary,
                ContentBlocks = null
            });
        }

        return cards;
    }

    public static async Task AttachFilterableSpecsAsync(
        IReadOnlyList<ProductCardDto> cards,
        IProductRepository productRepository)
    {
        if (cards.Count == 0)
        {
            return;
        }

        var productIds = cards.Select(c => (long)c.Id).ToList();
        var attributeValues = await productRepository.GetFilterableAttributeValuesForProductsAsync(productIds);
        if (attributeValues.Count == 0)
        {
            return;
        }

        var specsByProductId = attributeValues
            .Where(v => v.AttributeDefinition != null)
            .GroupBy(v => (int)v.ProductId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(v => new ProductFilterSpecDto
                    {
                        AttributeDefinitionId = v.AttributeDefinitionId,
                        Code = string.IsNullOrWhiteSpace(v.AttributeDefinition.Code)
                            ? v.AttributeDefinitionId.ToString()
                            : v.AttributeDefinition.Code,
                        Name = v.AttributeDefinition.Name,
                        Value = ResolveAttributeDisplayValue(v) ?? string.Empty
                    })
                    .Where(spec => !string.IsNullOrWhiteSpace(spec.Value))
                    .OrderBy(spec => spec.Name)
                    .ThenBy(spec => spec.Code)
                    .ToList());

        foreach (var card in cards)
        {
            if (specsByProductId.TryGetValue(card.Id, out var specs) && specs.Count > 0)
            {
                card.FilterSpecs = specs;
            }
        }
    }

    public static string? ResolveThumbnailUrl(string? rawImagePath, IImageHelper imageHelper)
    {
        var normalized = NormalizeStoredPath(rawImagePath, imageHelper);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        return imageHelper.GetThumbnailUrl(normalized) ?? normalized;
    }

    public static async Task<string?> ResolveThumbnailUrlAsync(string? rawImagePath, IImageHelper imageHelper)
    {
        var normalized = NormalizeStoredPath(rawImagePath, imageHelper);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        var thumb = imageHelper.GetThumbnailUrl(normalized);
        if (!string.IsNullOrWhiteSpace(thumb) &&
            !string.Equals(thumb, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return thumb;
        }

        if (!Uri.TryCreate(normalized, UriKind.Absolute, out _) &&
            !normalized.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var ensured = await imageHelper.EnsureThumbnailAsync(normalized, DefaultThumbnailSize);
            if (!string.IsNullOrWhiteSpace(ensured))
            {
                return ensured;
            }
        }

        return thumb ?? normalized;
    }

    public static string? NormalizeStoredPath(string? value, IImageHelper imageHelper)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (value.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var helperNormalized = imageHelper.NormalizeMediaPath(value);
        if (!string.IsNullOrWhiteSpace(helperNormalized))
        {
            return helperNormalized;
        }

        return value.Trim().Replace('\\', '/').TrimStart('/');
    }

    private static string? ResolveAttributeDisplayValue(ProductAttributeValue value)
    {
        return value.AttributeDefinition.DataType switch
        {
            AttributeDataType.Integer => value.IntValue?.ToString(),
            AttributeDataType.Decimal => value.DecimalValue?.ToString(),
            AttributeDataType.Boolean => value.BoolValue?.ToString().ToLowerInvariant(),
            AttributeDataType.Date => value.DateValue?.ToString("yyyy-MM-dd"),
            AttributeDataType.Select => ResolveSingleOptionValue(value),
            AttributeDataType.MultiSelect => ResolveMultipleOptionValues(value),
            _ => value.StringValue
        };
    }

    private static string? ResolveSingleOptionValue(ProductAttributeValue value)
    {
        var option = value.AttributeOption
            ?? value.AttributeDefinition.Options.FirstOrDefault(o => o.Id == value.AttributeOptionId);

        return option?.Label ?? option?.Value ?? value.StringValue ?? value.AttributeOptionId?.ToString();
    }

    private static string? ResolveMultipleOptionValues(ProductAttributeValue value)
    {
        if (string.IsNullOrWhiteSpace(value.AttributeOptionIds))
        {
            return value.StringValue;
        }

        int[] optionIds;
        try
        {
            optionIds = JsonSerializer.Deserialize<int[]>(value.AttributeOptionIds) ?? Array.Empty<int>();
        }
        catch (JsonException)
        {
            return value.StringValue;
        }

        if (optionIds.Length == 0)
        {
            return value.StringValue;
        }

        var labels = value.AttributeDefinition.Options
            .Where(o => optionIds.Contains(o.Id))
            .OrderBy(o => o.SortOrder)
            .ThenBy(o => o.Label ?? o.Value)
            .Select(o => o.Label ?? o.Value)
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .ToList();

        return labels.Count > 0 ? string.Join(", ", labels) : string.Join(", ", optionIds);
    }
}
