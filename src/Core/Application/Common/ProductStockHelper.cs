using Application.Configuration;
using Application.Interfaces;
using Domain.Entities;
using Domain.Enums;
using Microsoft.Extensions.Caching.Memory;

namespace Application.Common;

public static class ProductStockHelper
{
    public static readonly TimeSpan ProductDetailL1CacheTtl = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ProductDetailL2CacheTtl = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ProductDetailCacheTtl = ProductDetailL2CacheTtl;

    public static string GetProductCacheKey(long productId) => $"product:{productId}";

    public static string GetProductDetailCacheKey(long productId) => $"product:detail:{productId}";

    public static int ResolveStockQuantity(
        IEnumerable<ProductStock>? stocks,
        IEnumerable<ProductInventoryBatch>? batches)
    {
        if (stocks != null)
        {
            var hasPositiveStock = false;
            var stockSum = 0;

            foreach (var stock in stocks)
            {
                if (!stock.IsDeleted && stock.Quantity > 0)
                {
                    hasPositiveStock = true;
                    stockSum += stock.Quantity - stock.ReservedQuantity;
                }
            }

            if (hasPositiveStock)
            {
                return stockSum;
            }
        }

        if (batches == null)
        {
            return 0;
        }

        var batchSum = 0;
        foreach (var batch in batches)
        {
            if (!batch.IsDeleted)
            {
                batchSum += batch.Quantity - batch.SoldQuantity;
            }
        }

        return batchSum;
    }

    public static bool ComputeIsInStock(
        ProductAvailability availability,
        int stockQuantity,
        IEnumerable<ProductInventoryBatch>? batches)
    {
        var hasStockTrackedBatches = batches?.Any(b => !b.IsDeleted && b.Quantity > 0) ?? false;
        return ComputeIsInStock(availability, stockQuantity, hasStockTrackedBatches);
    }

    public static bool ComputeIsInStock(
        ProductAvailability availability,
        int stockQuantity,
        bool hasStockTrackedBatches)
    {
        if (availability != ProductAvailability.Available)
        {
            return false;
        }

        return stockQuantity > 0 || !hasStockTrackedBatches;
    }

    public static async Task InvalidateProductCachesAsync(
        long productId,
        IHomeCacheService? homeCacheService,
        IRedisCacheService? cacheService,
        IMemoryCache? memoryCache = null)
    {
        homeCacheService?.Invalidate();
        if (homeCacheService != null)
        {
            await homeCacheService.ClearDistributedAsync();
        }

        var productKey = GetProductCacheKey(productId);
        var detailKey = GetProductDetailCacheKey(productId);
        var seoProductKey = SeoCacheKeys.ProductRender(productId);

        memoryCache?.Remove(productKey);
        memoryCache?.Remove(detailKey);
        memoryCache?.Remove("global-search:version");
        memoryCache?.Remove(SeoCacheKeys.SitemapXml);
        memoryCache?.Remove(seoProductKey);

        if (cacheService != null)
        {
            await cacheService.RemoveCachedDataAsync(productKey);
            await cacheService.RemoveCachedDataAsync(detailKey);
            await cacheService.RemoveCachedDataAsync(SeoCacheKeys.SitemapXml);
            await cacheService.RemoveCachedDataAsync(seoProductKey);
        }

        await ReferenceCacheHelper.BumpVersionAsync(memoryCache, cacheService, SeoCacheKeys.RenderVersion);
    }
}
