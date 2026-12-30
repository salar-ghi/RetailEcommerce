using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Infrastructure;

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

    private static readonly ConcurrentDictionary<Type, FieldInfo?> QueryContextFactoryFieldCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> DependenciesPropertyCache = new();
    private static readonly ConcurrentDictionary<Type, FieldInfo?> DependenciesFieldCache = new();
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> CurrentContextPropertyCache = new();

    internal static DbContext? TryResolveDbContext<T>(IQueryable<T> query)
    {
        if (query is EnumerableQuery || query.Provider == null)
        {
            return null;
        }

        var provider = query.Provider;
        var compilerField = QueryCompilerFieldCache.GetOrAdd(
            provider.GetType(),
            static t => t.GetField("_queryCompiler", BindingFlags.Instance | BindingFlags.NonPublic));
        var queryCompiler = compilerField?.GetValue(provider);
        if (queryCompiler == null)
        {
            return null;
        }

        var factoryField = QueryContextFactoryFieldCache.GetOrAdd(
            queryCompiler.GetType(),
            static t => t.GetField("_queryContextFactory", BindingFlags.Instance | BindingFlags.NonPublic));
        var queryContextFactory = factoryField?.GetValue(queryCompiler);
        if (queryContextFactory == null)
        {
            return null;
        }

        var factoryType = queryContextFactory.GetType();
        var depsProp = DependenciesPropertyCache.GetOrAdd(
            factoryType,
            static t => t.GetProperty("Dependencies", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        object? deps = depsProp?.GetValue(queryContextFactory);
        if (deps == null)
        {
            var depsField = DependenciesFieldCache.GetOrAdd(
                factoryType,
                static t => t.GetField("_dependencies", BindingFlags.Instance | BindingFlags.NonPublic));
            deps = depsField?.GetValue(queryContextFactory);
        }

        if (deps == null)
        {
            return null;
        }

        var currentCtxProp = CurrentContextPropertyCache.GetOrAdd(
            deps.GetType(),
            static t => t.GetProperty("CurrentContext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
        if (currentCtxProp?.GetValue(deps) is ICurrentDbContext currentDbContext)
        {
            return currentDbContext.Context;
        }

        return null;
    }

    private sealed record ProductCardBaseRow(
        int Id,
        string Name,
        string? BrandName,
        int CategoryId,
        string CategoryName,
        string? PricingStrategy,
        string? WarrantyName,
        int? WarrantyDurationMonths,
        ProductAvailability Availability,
        DateTime CreatedTime,
        string? Description);

    public static Task<List<ProductCardDto>> ProjectToProductCardsAsync(
        IQueryable<Product> query,
        IImageHelper imageHelper,
        DateTime? utcNow = null,
        bool includeContentBlocks = false,
        bool includeIntroSummary = false)
    {
        var newCutoff = (utcNow ?? DateTime.UtcNow).AddDays(-NewProductDaysWindow);

        if (!includeContentBlocks)
        {
            return ProjectToLeanProductCardsAsync(query, imageHelper, newCutoff, includeIntroSummary);
        }

        return ProjectToProductCardsCoreAsync(
            query,
            imageHelper,
            newCutoff,
            includeContentBlocks: true,
            includeIntroSummary: includeIntroSummary);
    }

    /// <summary>
    /// Lean 2-phase catalog card projection: loads base scalars in Phase 1 and executes flat,
    /// index-backed batched lookups in Phase 2; skips ContentBlocks completely unless requested.
    /// </summary>
    private static Task<List<ProductCardDto>> ProjectToLeanProductCardsAsync(
        IQueryable<Product> query,
        IImageHelper imageHelper,
        DateTime newCutoff,
        bool includeIntroSummary = false)
    {
        return ProjectToProductCardsCoreAsync(
            query,
            imageHelper,
            newCutoff,
            includeContentBlocks: false,
            includeIntroSummary: includeIntroSummary);
    }

    private static async Task<List<ProductCardDto>> ProjectToProductCardsCoreAsync(
        IQueryable<Product> query,
        IImageHelper imageHelper,
        DateTime newCutoff,
        bool includeContentBlocks,
        bool includeIntroSummary)
    {
        var dbContext = TryResolveDbContext(query);
        if (dbContext == null)
        {
            return await ProjectInMemoryProductCardsAsync(
                query,
                imageHelper,
                newCutoff,
                includeContentBlocks,
                includeIntroSummary);
        }

        // Phase 1: Single flat query returning only the requested page's base product rows
        var baseQuery = includeIntroSummary
            ? query.AsNoTracking().Select(p => new ProductCardBaseRow(
                (int)p.Id,
                p.Name,
                p.Brand != null ? p.Brand.Name : null,
                p.CategoryId,
                p.Category != null ? p.Category.Name : string.Empty,
                p.PricingStrategy,
                p.WarrantyName,
                p.WarrantyDurationMonths,
                p.Availability,
                p.CreatedTime,
                p.Description))
            : query.AsNoTracking().Select(p => new ProductCardBaseRow(
                (int)p.Id,
                p.Name,
                p.Brand != null ? p.Brand.Name : null,
                p.CategoryId,
                p.Category != null ? p.Category.Name : string.Empty,
                p.PricingStrategy,
                p.WarrantyName,
                p.WarrantyDurationMonths,
                p.Availability,
                p.CreatedTime,
                null));

        var baseRows = await baseQuery.ToListAsync();
        if (baseRows.Count == 0)
        {
            return new List<ProductCardDto>();
        }

        var productIds = baseRows.Select(r => (long)r.Id).Distinct().ToList();

        // Phase 2: Flat WHERE ProductId IN (...) batched lookups (zero ROW_NUMBER(), zero correlated subqueries)
        var coverImagesByProduct = await LoadBatchedCoverImagesAsync(dbContext, productIds);
        var batchesByProduct = await LoadBatchedInventoryBatchesAsync(dbContext, productIds);
        var stocksByProduct = await LoadBatchedStocksAsync(dbContext, productIds);
        var reviewsByProduct = await LoadBatchedReviewStatsAsync(dbContext, productIds);

        Dictionary<long, List<ProductContentBlockDto>>? fullBlocksByProduct = null;
        Dictionary<long, string?>? introBlockTextByProduct = null;
        HashSet<long>? productsWithIntroBlocks = null;

        if (includeContentBlocks)
        {
            fullBlocksByProduct = await LoadBatchedContentBlocksAsync(dbContext, productIds, imageHelper);
        }
        else if (includeIntroSummary)
        {
            (productsWithIntroBlocks, introBlockTextByProduct) =
                await LoadBatchedIntroSummariesAsync(dbContext, productIds);
        }

        var cards = new List<ProductCardDto>(baseRows.Count);
        foreach (var row in baseRows)
        {
            long productId = row.Id;
            coverImagesByProduct.TryGetValue(productId, out var rawCoverImage);
            batchesByProduct.TryGetValue(productId, out var productBatches);
            var hasActiveStocks = stocksByProduct.TryGetValue(productId, out var activeStockQty);
            var hasReviewStats = reviewsByProduct.TryGetValue(productId, out var reviewStats);

            List<ProductContentBlockDto>? blocks = null;
            bool hasIntroduction;
            string? introSummary = null;

            if (includeContentBlocks)
            {
                if (fullBlocksByProduct != null &&
                    fullBlocksByProduct.TryGetValue(productId, out var loadedBlocks) &&
                    loadedBlocks.Count > 0)
                {
                    blocks = loadedBlocks;
                    hasIntroduction = true;
                    introSummary = ProductContentBlockHelper.BuildIntroSummaryFromTexts(
                        loadedBlocks.Select(b => b.Text),
                        includeIntroSummary ? row.Description : null);
                }
                else
                {
                    hasIntroduction = false;
                    introSummary = includeIntroSummary
                        ? ProductContentBlockHelper.BuildIntroSummaryFromTexts(null, row.Description)
                        : null;
                }
            }
            else if (includeIntroSummary)
            {
                hasIntroduction = productsWithIntroBlocks != null && productsWithIntroBlocks.Contains(productId);
                string? introText = null;
                introBlockTextByProduct?.TryGetValue(productId, out introText);
                introSummary = ProductContentBlockHelper.BuildIntroSummaryFromTexts(
                    introText is not null ? new[] { introText } : null,
                    row.Description);
            }
            else
            {
                hasIntroduction = false;
            }

            cards.Add(await BuildProductCardAsync(
                id: row.Id,
                name: row.Name,
                brandName: row.BrandName,
                categoryId: row.CategoryId,
                categoryName: row.CategoryName,
                pricingStrategy: row.PricingStrategy,
                warrantyName: row.WarrantyName,
                warrantyDurationMonths: row.WarrantyDurationMonths,
                availability: row.Availability,
                createdTime: row.CreatedTime,
                newCutoff: newCutoff,
                rawCoverImage: rawCoverImage,
                batches: productBatches,
                hasActiveStocks: hasActiveStocks,
                activeStockQty: activeStockQty,
                rating: hasReviewStats ? reviewStats.Rating : 0m,
                reviewCount: hasReviewStats ? reviewStats.ReviewCount : 0,
                hasIntroduction: hasIntroduction,
                introSummary: introSummary,
                contentBlocks: blocks,
                imageHelper: imageHelper));
        }

        return cards;
    }

    public static async Task<Dictionary<long, string?>> LoadBatchedCoverImagesAsync(
        DbContext dbContext,
        IReadOnlyCollection<long> productIds,
        CancellationToken cancellationToken = default)
    {
        if (productIds.Count == 0)
        {
            return new Dictionary<long, string?>();
        }

        var rows = await dbContext.Set<ProductImage>()
            .AsNoTracking()
            .Where(i => productIds.Contains(i.ProductId) &&
                        !i.IsDeleted &&
                        i.ImageUrl != null &&
                        !i.ImageUrl.StartsWith("data:"))
            .Select(i => new
            {
                i.ProductId,
                i.Id,
                i.ImageUrl,
                i.IsPrimary
            })
            .ToListAsync(cancellationToken);

        var bestByProduct = new Dictionary<long, (long Id, bool IsPrimary, string Url)>(productIds.Count);
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.ImageUrl) ||
                row.ImageUrl.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!bestByProduct.TryGetValue(row.ProductId, out var current) ||
                (row.IsPrimary && !current.IsPrimary) ||
                (row.IsPrimary == current.IsPrimary && row.Id < current.Id))
            {
                bestByProduct[row.ProductId] = (row.Id, row.IsPrimary, row.ImageUrl);
            }
        }

        var result = new Dictionary<long, string?>(bestByProduct.Count);
        foreach (var kvp in bestByProduct)
        {
            result[kvp.Key] = kvp.Value.Url;
        }

        return result;
    }

    public static async Task<Dictionary<long, List<ProductBatchPriceSnapshot>>> LoadBatchedInventoryBatchesAsync(
        DbContext dbContext,
        IReadOnlyCollection<long> productIds,
        CancellationToken cancellationToken = default)
    {
        if (productIds.Count == 0)
        {
            return new Dictionary<long, List<ProductBatchPriceSnapshot>>();
        }

        var rows = await dbContext.Set<ProductInventoryBatch>()
            .AsNoTracking()
            .Where(b => productIds.Contains(b.ProductId) && !b.IsDeleted)
            .Select(b => new
            {
                b.ProductId,
                b.Id,
                b.SellingPrice,
                b.CostPrice,
                b.EffectiveDate,
                b.CreatedTime,
                b.Quantity,
                b.SoldQuantity
            })
            .ToListAsync(cancellationToken);

        var byProduct = new Dictionary<long, List<ProductBatchPriceSnapshot>>(productIds.Count);
        foreach (var row in rows)
        {
            if (!byProduct.TryGetValue(row.ProductId, out var list))
            {
                list = new List<ProductBatchPriceSnapshot>();
                byProduct[row.ProductId] = list;
            }

            list.Add(new ProductBatchPriceSnapshot(
                row.Id,
                row.SellingPrice,
                row.CostPrice,
                row.EffectiveDate,
                row.CreatedTime,
                row.Quantity,
                row.SoldQuantity,
                IsDeleted: false));
        }

        return byProduct;
    }

    public static async Task<Dictionary<long, int>> LoadBatchedStocksAsync(
        DbContext dbContext,
        IReadOnlyCollection<long> productIds,
        CancellationToken cancellationToken = default)
    {
        if (productIds.Count == 0)
        {
            return new Dictionary<long, int>();
        }

        var rows = await dbContext.Set<ProductStock>()
            .AsNoTracking()
            .Where(st => productIds.Contains(st.ProductId) && !st.IsDeleted && st.Quantity > 0)
            .GroupBy(st => st.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                StockQty = g.Sum(st => st.Quantity - st.ReservedQuantity)
            })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(r => r.ProductId, r => r.StockQty);
    }

    private static async Task<Dictionary<long, (decimal Rating, int ReviewCount)>> LoadBatchedReviewStatsAsync(
        DbContext dbContext,
        IReadOnlyCollection<long> productIds,
        CancellationToken cancellationToken = default)
    {
        if (productIds.Count == 0)
        {
            return new Dictionary<long, (decimal Rating, int ReviewCount)>();
        }

        var rows = await dbContext.Set<ProductReview>()
            .AsNoTracking()
            .Where(r => productIds.Contains(r.ProductId) &&
                        !r.IsDeleted &&
                        r.IsApproved &&
                        r.Status == ProductReviewStatus.Approved)
            .GroupBy(r => r.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                AvgRating = g.Average(r => (double)r.Rating),
                ReviewCount = g.Count()
            })
            .ToListAsync(cancellationToken);

        var result = new Dictionary<long, (decimal Rating, int ReviewCount)>(rows.Count);
        foreach (var row in rows)
        {
            result[row.ProductId] = (
                Math.Round((decimal)row.AvgRating, 2, MidpointRounding.AwayFromZero),
                row.ReviewCount);
        }

        return result;
    }

    private static async Task<Dictionary<long, List<ProductContentBlockDto>>> LoadBatchedContentBlocksAsync(
        DbContext dbContext,
        IReadOnlyCollection<long> productIds,
        IImageHelper imageHelper,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<long, List<ProductContentBlockDto>>();
        if (productIds.Count == 0)
        {
            return result;
        }

        var rows = await dbContext.Set<ProductContentBlock>()
            .AsNoTracking()
            .Where(b => productIds.Contains(b.ProductId) && !b.IsDeleted)
            .OrderBy(b => b.ProductId)
            .ThenBy(b => b.SortOrder)
            .ThenBy(b => b.Id)
            .Select(b => new
            {
                b.ProductId,
                b.Id,
                b.ClientId,
                b.Type,
                b.Text,
                b.ImageUrl,
                b.Caption,
                b.SortOrder
            })
            .ToListAsync(cancellationToken);

        foreach (var block in rows)
        {
            if (!result.TryGetValue(block.ProductId, out var list))
            {
                list = new List<ProductContentBlockDto>();
                result[block.ProductId] = list;
            }

            list.Add(new ProductContentBlockDto
            {
                Id = string.IsNullOrWhiteSpace(block.ClientId) ? block.Id.ToString() : block.ClientId,
                Type = block.Type,
                Text = block.Text,
                Image = NormalizeStoredPath(block.ImageUrl, imageHelper),
                Caption = block.Caption,
                SortOrder = block.SortOrder
            });
        }

        return result;
    }

    private static async Task<(HashSet<long> ProductsWithIntro, Dictionary<long, string?> IntroTextByProduct)>
        LoadBatchedIntroSummariesAsync(
            DbContext dbContext,
            IReadOnlyCollection<long> productIds,
            CancellationToken cancellationToken = default)
    {
        var productsWithIntro = new HashSet<long>();
        var introTextByProduct = new Dictionary<long, string?>();
        if (productIds.Count == 0)
        {
            return (productsWithIntro, introTextByProduct);
        }

        var rows = await dbContext.Set<ProductContentBlock>()
            .AsNoTracking()
            .Where(b => productIds.Contains(b.ProductId) && !b.IsDeleted)
            .OrderBy(b => b.ProductId)
            .ThenBy(b => b.SortOrder)
            .ThenBy(b => b.Id)
            .Select(b => new
            {
                b.ProductId,
                b.Id,
                b.Type,
                b.Text,
                b.SortOrder
            })
            .ToListAsync(cancellationToken);

        var preferredParagraphByProduct = new Dictionary<long, string>();
        var fallbackTextByProduct = new Dictionary<long, string>();

        foreach (var row in rows)
        {
            productsWithIntro.Add(row.ProductId);

            if (string.IsNullOrWhiteSpace(row.Text))
            {
                continue;
            }

            if (row.Type == "paragraph")
            {
                preferredParagraphByProduct.TryAdd(row.ProductId, row.Text);
            }
            else
            {
                fallbackTextByProduct.TryAdd(row.ProductId, row.Text);
            }
        }

        foreach (var productId in productsWithIntro)
        {
            if (preferredParagraphByProduct.TryGetValue(productId, out var para))
            {
                introTextByProduct[productId] = para;
            }
            else if (fallbackTextByProduct.TryGetValue(productId, out var fallback))
            {
                introTextByProduct[productId] = fallback;
            }
        }

        return (productsWithIntro, introTextByProduct);
    }

    public static async Task<ProductCardDto> BuildProductCardAsync(
        int id,
        string name,
        string? brandName,
        int categoryId,
        string categoryName,
        string? pricingStrategy,
        string? warrantyName,
        int? warrantyDurationMonths,
        ProductAvailability availability,
        DateTime createdTime,
        DateTime newCutoff,
        string? rawCoverImage,
        IReadOnlyList<ProductBatchPriceSnapshot>? batches,
        bool hasActiveStocks,
        int activeStockQty,
        decimal rating,
        int reviewCount,
        bool hasIntroduction,
        string? introSummary,
        List<ProductContentBlockDto>? contentBlocks,
        IImageHelper imageHelper)
    {
        var normalizedStrategy = ProductPricingCalculator.NormalizeStrategy(pricingStrategy);
        var resolvedDiscount = ProductPricingCalculator.ResolveDiscount(normalizedStrategy, batches);
        var resolvedPrice = ProductPricingCalculator.ResolveDisplayPrice(normalizedStrategy, batches);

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

        int batchStockQty = 0;
        bool hasStockTrackedBatches = false;
        if (batches is { Count: > 0 })
        {
            for (var i = 0; i < batches.Count; i++)
            {
                var b = batches[i];
                if (b.IsDeleted)
                    continue;
                batchStockQty += b.Quantity - b.SoldQuantity;
                if (b.Quantity > 0)
                    hasStockTrackedBatches = true;
            }
        }

        var stockQuantity = hasActiveStocks ? activeStockQty : batchStockQty;
        var thumbUrl = await ResolveThumbnailUrlAsync(rawCoverImage, imageHelper);

        return new ProductCardDto
        {
            Id = id,
            Name = name,
            BrandName = brandName,
            CategoryId = categoryId,
            CategoryName = categoryName,
            CoverImage = thumbUrl,
            ThumbnailUrl = thumbUrl,
            Price = price,
            DiscountPrice = discountPrice,
            DiscountPercentage = discountPercentage,
            PricingStrategy = normalizedStrategy,
            WarrantyName = warrantyName,
            WarrantyDurationMonths = warrantyDurationMonths,
            WarrantyLabel = ProductWarrantyHelper.BuildWarrantyLabel(warrantyName, warrantyDurationMonths),
            Rating = Math.Round(rating, 2, MidpointRounding.AwayFromZero),
            ReviewCount = reviewCount,
            StockQuantity = stockQuantity,
            IsInStock = ProductStockHelper.ComputeIsInStock(
                availability,
                stockQuantity,
                hasStockTrackedBatches),
            Availability = FormatAvailability(availability),
            IsNew = createdTime >= newCutoff,
            CreatedAt = createdTime,
            HasIntroduction = hasIntroduction,
            IntroSummary = introSummary,
            ContentBlocks = contentBlocks
        };
    }

    public static string FormatAvailability(ProductAvailability availability) => availability switch
    {
        ProductAvailability.Available => "available",
        ProductAvailability.Unavailable => "unavailable",
        ProductAvailability.Discontinued => "discontinued",
        ProductAvailability.OutOfStock => "outofstock",
        _ => "draft"
    };

    private static async Task<List<ProductCardDto>> ProjectInMemoryProductCardsAsync(
        IQueryable<Product> query,
        IImageHelper imageHelper,
        DateTime newCutoff,
        bool includeContentBlocks,
        bool includeIntroSummary)
    {
        var products = query.ToList();
        var cards = new List<ProductCardDto>(products.Count);

        foreach (var p in products)
        {
            var rawCover = p.Images?
                .Where(i => !i.IsDeleted && !string.IsNullOrWhiteSpace(i.ImageUrl) && !i.ImageUrl.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(i => i.IsPrimary)
                .ThenBy(i => i.Id)
                .Select(i => i.ImageUrl)
                .FirstOrDefault();

            var batches = p.Batches?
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
                .ToList();

            var activeStocks = p.Stocks?
                .Where(st => !st.IsDeleted && st.Quantity > 0)
                .ToList();
            var hasActiveStocks = activeStocks is { Count: > 0 };
            var activeStockQty = hasActiveStocks ? activeStocks!.Sum(st => st.Quantity - st.ReservedQuantity) : 0;

            var approvedReviews = p.Reviews?
                .Where(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved)
                .ToList();
            var reviewCount = approvedReviews?.Count ?? 0;
            var rating = reviewCount > 0 ? (decimal)approvedReviews!.Average(r => r.Rating) : 0m;

            List<ProductContentBlockDto>? blocks = null;
            bool hasIntroduction = false;
            string? introSummary = null;

            if (includeContentBlocks || includeIntroSummary)
            {
                var nonDeletedBlocks = p.ContentBlocks?
                    .Where(b => !b.IsDeleted)
                    .OrderBy(b => b.SortOrder)
                    .ThenBy(b => b.Id)
                    .ToList();
                hasIntroduction = nonDeletedBlocks is { Count: > 0 };

                if (includeContentBlocks && nonDeletedBlocks is { Count: > 0 })
                {
                    blocks = nonDeletedBlocks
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
                        blocks.Select(b => b.Text),
                        includeIntroSummary ? p.Description : null);
                }
                else if (includeIntroSummary)
                {
                    var introText = nonDeletedBlocks?
                        .Where(b => !string.IsNullOrWhiteSpace(b.Text))
                        .OrderBy(b => b.Type == "paragraph" ? 0 : 1)
                        .ThenBy(b => b.SortOrder)
                        .ThenBy(b => b.Id)
                        .Select(b => b.Text)
                        .FirstOrDefault();
                    introSummary = ProductContentBlockHelper.BuildIntroSummaryFromTexts(
                        introText is not null ? new[] { introText } : null,
                        p.Description);
                }
            }

            cards.Add(await BuildProductCardAsync(
                id: (int)p.Id,
                name: p.Name,
                brandName: p.Brand?.Name,
                categoryId: p.CategoryId,
                categoryName: p.Category?.Name ?? string.Empty,
                pricingStrategy: p.PricingStrategy,
                warrantyName: p.WarrantyName,
                warrantyDurationMonths: p.WarrantyDurationMonths,
                availability: p.Availability,
                createdTime: p.CreatedTime,
                newCutoff: newCutoff,
                rawCoverImage: rawCover,
                batches: batches,
                hasActiveStocks: hasActiveStocks,
                activeStockQty: activeStockQty,
                rating: rating,
                reviewCount: reviewCount,
                hasIntroduction: hasIntroduction,
                introSummary: introSummary,
                contentBlocks: blocks,
                imageHelper: imageHelper));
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
