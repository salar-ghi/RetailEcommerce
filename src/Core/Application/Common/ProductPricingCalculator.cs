namespace Application.Common;

public readonly record struct ProductBatchPriceSnapshot(
    long Id,
    decimal SellingPrice,
    decimal CostPrice,
    DateTime EffectiveDate,
    DateTime CreatedTime,
    int Quantity,
    int SoldQuantity,
    bool IsDeleted = false);

public sealed record ResolvedProductDiscount(
    decimal OriginalPrice,
    decimal DiscountPrice,
    int Percentage);

/// <summary>
/// Single source of truth for resolving a product's customer-facing selling price
/// and discount across multiple inventory batches according to its PricingStrategy.
/// </summary>
public static class ProductPricingCalculator
{
    public const string StrategyFifo = "fifo";
    public const string StrategyLatest = "latest";
    public const string StrategyAverage = "average";
    public const string StrategyLifo = "lifo";
    public const string StrategyHighest = "highest";
    public const string StrategyLowest = "lowest";

    public static string NormalizeStrategy(string? pricingStrategy)
    {
        return pricingStrategy?.Trim().Replace("-", "_").Replace(" ", "_").ToLowerInvariant() switch
        {
            "latest" or "latest_input" or "latest_price" or "last" or "newest" => StrategyLatest,
            "average" or "avg" or "weighted_average" or "weighted" => StrategyAverage,
            "lifo" => StrategyLifo,
            "highest" or "max" or "maximum" => StrategyHighest,
            "lowest" or "min" or "minimum" => StrategyLowest,
            _ => StrategyFifo
        };
    }

    public static decimal ResolveDisplayPrice(Product product)
    {
        if (product == null)
            return 0m;

        return ResolveDisplayPrice(product.PricingStrategy, product.Batches);
    }

    public static decimal ResolveDisplayPrice(string? pricingStrategy, IEnumerable<ProductInventoryBatch>? batches)
    {
        if (batches == null)
            return 0m;

        return ResolveDisplayPrice(
            pricingStrategy,
            batches.Select(ToSnapshot));
    }

    public static decimal ResolveDisplayPrice(string? pricingStrategy, IEnumerable<HomeProductBatchPriceDto>? batches)
    {
        if (batches == null)
            return 0m;

        return ResolveDisplayPrice(
            pricingStrategy,
            batches.Select(ToSnapshot));
    }

    public static decimal ResolveDisplayPrice(string? pricingStrategy, IEnumerable<ProductBatchPriceSnapshot>? batches)
    {
        var activeBatches = SelectCandidateBatches(batches);
        if (activeBatches.Count == 0)
            return 0m;

        return NormalizeStrategy(pricingStrategy) switch
        {
            StrategyLatest or StrategyLifo => activeBatches
                .OrderByDescending(batch => batch.EffectiveDate)
                .ThenByDescending(batch => batch.CreatedTime)
                .ThenByDescending(batch => batch.Id)
                .First()
                .SellingPrice,

            StrategyAverage => ResolveWeightedAveragePrice(activeBatches),

            StrategyHighest => activeBatches.Max(batch => batch.SellingPrice),

            StrategyLowest => activeBatches.Min(batch => batch.SellingPrice),

            _ => activeBatches
                .OrderBy(batch => batch.EffectiveDate)
                .ThenBy(batch => batch.CreatedTime)
                .ThenBy(batch => batch.Id)
                .First()
                .SellingPrice
        };
    }

    public static ResolvedProductDiscount? ResolveDiscount(string? pricingStrategy, IEnumerable<HomeProductBatchPriceDto>? batches)
    {
        if (batches == null)
            return null;

        return ResolveDiscount(pricingStrategy, batches.Select(ToSnapshot));
    }

    public static ResolvedProductDiscount? ResolveDiscount(string? pricingStrategy, IEnumerable<ProductBatchPriceSnapshot>? batches)
    {
        var activeBatches = SelectCandidateBatches(batches);
        if (activeBatches.Count == 0)
            return null;

        var strategy = NormalizeStrategy(pricingStrategy);
        if (strategy == StrategyAverage)
        {
            var avgSelling = ResolveWeightedAveragePrice(activeBatches);
            var avgCost = ResolveWeightedAverageCost(activeBatches);
            return BuildDiscount(avgCost, avgSelling);
        }

        var selectedBatch = strategy switch
        {
            StrategyLatest or StrategyLifo => activeBatches
                .OrderByDescending(batch => batch.EffectiveDate)
                .ThenByDescending(batch => batch.CreatedTime)
                .ThenByDescending(batch => batch.Id)
                .First(),
            StrategyHighest => activeBatches
                .OrderByDescending(batch => batch.SellingPrice)
                .ThenByDescending(batch => batch.EffectiveDate)
                .First(),
            StrategyLowest => activeBatches
                .OrderBy(batch => batch.SellingPrice)
                .ThenBy(batch => batch.EffectiveDate)
                .First(),
            _ => activeBatches
                .OrderBy(batch => batch.EffectiveDate)
                .ThenBy(batch => batch.CreatedTime)
                .ThenBy(batch => batch.Id)
                .First()
        };

        return BuildDiscount(selectedBatch.CostPrice, selectedBatch.SellingPrice);
    }

    private static ResolvedProductDiscount? BuildDiscount(decimal costPrice, decimal sellingPrice)
    {
        if (costPrice <= sellingPrice || sellingPrice <= 0)
            return null;

        var percentage = (int)Math.Round((costPrice - sellingPrice) * 100m / costPrice);
        return percentage > 0
            ? new ResolvedProductDiscount(costPrice, sellingPrice, percentage)
            : null;
    }

    private static List<ProductBatchPriceSnapshot> SelectCandidateBatches(IEnumerable<ProductBatchPriceSnapshot>? batches)
    {
        if (batches == null)
            return new List<ProductBatchPriceSnapshot>();

        var nonDeleted = batches.Where(batch => !batch.IsDeleted).ToList();
        if (nonDeleted.Count == 0)
            return nonDeleted;

        var available = nonDeleted.Where(batch => batch.Quantity - batch.SoldQuantity > 0).ToList();
        var pool = available.Count > 0 ? available : nonDeleted;

        var priced = pool.Where(batch => batch.SellingPrice > 0).ToList();
        return priced.Count > 0 ? priced : pool;
    }

    private static decimal ResolveWeightedAveragePrice(IReadOnlyList<ProductBatchPriceSnapshot> batches)
    {
        var weightedBatches = batches
            .Select(batch => new
            {
                batch.SellingPrice,
                Remaining = Math.Max(batch.Quantity - batch.SoldQuantity, 0)
            })
            .Where(batch => batch.Remaining > 0)
            .ToList();

        if (weightedBatches.Count == 0)
        {
            return Math.Round(batches.Average(batch => batch.SellingPrice), 2, MidpointRounding.AwayFromZero);
        }

        var totalQuantity = weightedBatches.Sum(batch => batch.Remaining);
        var totalPrice = weightedBatches.Sum(batch => batch.SellingPrice * batch.Remaining);

        return Math.Round(totalPrice / totalQuantity, 2, MidpointRounding.AwayFromZero);
    }

    private static decimal ResolveWeightedAverageCost(IReadOnlyList<ProductBatchPriceSnapshot> batches)
    {
        var weightedBatches = batches
            .Select(batch => new
            {
                batch.CostPrice,
                Remaining = Math.Max(batch.Quantity - batch.SoldQuantity, 0)
            })
            .Where(batch => batch.Remaining > 0)
            .ToList();

        if (weightedBatches.Count == 0)
        {
            return Math.Round(batches.Average(batch => batch.CostPrice), 2, MidpointRounding.AwayFromZero);
        }

        var totalQuantity = weightedBatches.Sum(batch => batch.Remaining);
        var totalCost = weightedBatches.Sum(batch => batch.CostPrice * batch.Remaining);

        return Math.Round(totalCost / totalQuantity, 2, MidpointRounding.AwayFromZero);
    }

    private static ProductBatchPriceSnapshot ToSnapshot(ProductInventoryBatch batch) => new(
        batch.Id,
        batch.SellingPrice,
        batch.CostPrice,
        batch.EffectiveDate,
        batch.CreatedTime,
        batch.Quantity,
        batch.SoldQuantity,
        batch.IsDeleted);

    private static ProductBatchPriceSnapshot ToSnapshot(HomeProductBatchPriceDto batch) => new(
        batch.Id,
        batch.Amount,
        batch.CostPrice,
        batch.EffectiveDate,
        batch.CreatedTime,
        batch.Quantity,
        batch.SoldQuantity);
}
