using Domain.Enums;
using Microsoft.Extensions.Caching.Memory;

namespace Application.Common;

public static class ReferenceCacheKeys
{
    public static readonly TimeSpan DefaultL1Ttl = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DefaultL2Ttl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan VersionL1Ttl = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan VersionL2Ttl = TimeSpan.FromHours(24);

    public const string CategoriesAll = "ref:categories:all";
    public const string CategoriesDetails = "ref:categories:details";
    public const string CategoriesLookup = "ref:categories:lookup";
    public const string CategoriesWithCounts = "ref:categories:with-counts";
    public const string CategoriesTree = "ref:categories:tree";
    public static string CategoryById(int id) => $"ref:categories:id:{id}";

    public const string BrandsAll = "ref:brands:all";
    public const string BrandsLookup = "ref:brands:lookup";
    public static string BrandById(int id) => $"ref:brands:id:{id}";

    public const string AttributeDefinitionsAll = "ref:attr-defs:all";
    public static string AttributeDefinitionById(int id) => $"ref:attr-defs:id:{id}";

    public const string CategoryAttributeDefinitionsVersion = "ref:cat-attr-defs:version";
    public static string CategoryAttributeDefinitionsByCategory(int categoryId, string version) =>
        $"ref:cat-attr-defs:v{version}:cat:{categoryId}";

    public const string BannersAll = "ref:banners:all";
    public const string BannersActive = "ref:banners:active";
    public const string BannerPlacementsAll = "ref:banner-placements:all";
    public static string BannerById(int id) => $"ref:banners:id:{id}";
    public static string BannerPlacementById(int id) => $"ref:banner-placements:id:{id}";
    public static string BannersByPlacement(BannerPageCode code) => $"ref:banners:placement:{code}";
}

/// <summary>
/// Two-level (L1 IMemoryCache + L2 IRedisCacheService) cache helper for rarely changing reference data
/// with explicit mutation-based invalidation and Redis-safe version tokens for parameterized keys.
/// </summary>
public static class ReferenceCacheHelper
{
    private static readonly BannerPageCode[] AllBannerPageCodes = Enum.GetValues<BannerPageCode>();

    public static async Task<T> GetOrCreateAsync<T>(
        string key,
        Func<Task<T>> factory,
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache,
        TimeSpan? l1Ttl = null,
        TimeSpan? l2Ttl = null)
    {
        if (memoryCache != null && memoryCache.TryGetValue<T>(key, out var l1Value) && l1Value is not null)
        {
            return l1Value;
        }

        if (redisCache != null)
        {
            var l2Value = await redisCache.GetCachedDataAsync<T>(key);
            if (l2Value is not null)
            {
                memoryCache?.Set(key, l2Value, l1Ttl ?? ReferenceCacheKeys.DefaultL1Ttl);
                return l2Value;
            }
        }

        var value = await factory();
        if (value is not null)
        {
            memoryCache?.Set(key, value, l1Ttl ?? ReferenceCacheKeys.DefaultL1Ttl);
            if (redisCache != null)
            {
                await redisCache.SetCachedDataAsync(key, value, l2Ttl ?? ReferenceCacheKeys.DefaultL2Ttl);
            }
        }

        return value;
    }

    public static async Task RemoveAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache,
        params string[] keys)
    {
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;

            memoryCache?.Remove(key);
            if (redisCache != null)
            {
                await redisCache.RemoveCachedDataAsync(key);
            }
        }
    }

    public static async Task<string> GetVersionAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache,
        string versionKey)
    {
        if (memoryCache == null && redisCache == null)
        {
            return "0";
        }

        if (memoryCache != null && memoryCache.TryGetValue<string>(versionKey, out var cached) && !string.IsNullOrWhiteSpace(cached))
        {
            return cached;
        }

        if (redisCache != null)
        {
            var redisVersion = await redisCache.GetCachedDataAsync<string>(versionKey);
            if (!string.IsNullOrWhiteSpace(redisVersion))
            {
                memoryCache?.Set(versionKey, redisVersion, ReferenceCacheKeys.VersionL1Ttl);
                return redisVersion;
            }
        }

        var initialVersion = "1";
        memoryCache?.Set(versionKey, initialVersion, ReferenceCacheKeys.VersionL1Ttl);
        if (redisCache != null)
        {
            await redisCache.SetCachedDataAsync(versionKey, initialVersion, ReferenceCacheKeys.VersionL2Ttl);
        }

        return initialVersion;
    }

    public static async Task BumpVersionAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache,
        string versionKey)
    {
        var newVersion = Guid.NewGuid().ToString("N")[..12];
        memoryCache?.Set(versionKey, newVersion, ReferenceCacheKeys.VersionL1Ttl);
        if (redisCache != null)
        {
            await redisCache.SetCachedDataAsync(versionKey, newVersion, ReferenceCacheKeys.VersionL2Ttl);
        }
    }

    public static async Task InvalidateCategoriesAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache,
        int? categoryId = null)
    {
        var keys = new List<string>(9)
        {
            ReferenceCacheKeys.CategoriesAll,
            ReferenceCacheKeys.CategoriesDetails,
            ReferenceCacheKeys.CategoriesLookup,
            ReferenceCacheKeys.CategoriesWithCounts,
            ReferenceCacheKeys.CategoriesTree,
            ReferenceCacheKeys.BrandsAll,
            SeoCacheKeys.SitemapXml
        };

        if (categoryId.HasValue)
        {
            keys.Add(ReferenceCacheKeys.CategoryById(categoryId.Value));
        }

        await RemoveAsync(memoryCache, redisCache, keys.ToArray());
        await BumpVersionAsync(memoryCache, redisCache, ReferenceCacheKeys.CategoryAttributeDefinitionsVersion);
        await BumpVersionAsync(memoryCache, redisCache, SeoCacheKeys.RenderVersion);
    }

    public static Task InvalidateCategoryProductCountsAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache)
    {
        return RemoveAsync(
            memoryCache,
            redisCache,
            ReferenceCacheKeys.CategoriesWithCounts,
            ReferenceCacheKeys.CategoriesDetails,
            ReferenceCacheKeys.CategoriesTree);
    }

    public static Task InvalidateBrandsAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache,
        int? brandId = null)
    {
        if (brandId.HasValue)
        {
            return RemoveAsync(
                memoryCache,
                redisCache,
                ReferenceCacheKeys.BrandsAll,
                ReferenceCacheKeys.BrandsLookup,
                ReferenceCacheKeys.CategoriesDetails,
                ReferenceCacheKeys.BrandById(brandId.Value));
        }

        return RemoveAsync(
            memoryCache,
            redisCache,
            ReferenceCacheKeys.BrandsAll,
            ReferenceCacheKeys.BrandsLookup,
            ReferenceCacheKeys.CategoriesDetails);
    }

    public static async Task InvalidateAttributeDefinitionsAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache,
        int? attributeDefinitionId = null)
    {
        if (attributeDefinitionId.HasValue)
        {
            await RemoveAsync(
                memoryCache,
                redisCache,
                ReferenceCacheKeys.AttributeDefinitionsAll,
                ReferenceCacheKeys.AttributeDefinitionById(attributeDefinitionId.Value));
        }
        else
        {
            await RemoveAsync(memoryCache, redisCache, ReferenceCacheKeys.AttributeDefinitionsAll);
        }

        await BumpVersionAsync(memoryCache, redisCache, ReferenceCacheKeys.CategoryAttributeDefinitionsVersion);
    }

    public static Task InvalidateCategoryAttributeDefinitionsAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache)
    {
        return BumpVersionAsync(memoryCache, redisCache, ReferenceCacheKeys.CategoryAttributeDefinitionsVersion);
    }

    public static Task InvalidateBannersAsync(
        IMemoryCache? memoryCache,
        IRedisCacheService? redisCache,
        int? bannerId = null,
        int? placementId = null)
    {
        var keys = new List<string>(AllBannerPageCodes.Length + 5)
        {
            ReferenceCacheKeys.BannersAll,
            ReferenceCacheKeys.BannersActive,
            ReferenceCacheKeys.BannerPlacementsAll
        };

        foreach (var code in AllBannerPageCodes)
        {
            keys.Add(ReferenceCacheKeys.BannersByPlacement(code));
        }

        if (bannerId.HasValue)
        {
            keys.Add(ReferenceCacheKeys.BannerById(bannerId.Value));
        }

        if (placementId.HasValue)
        {
            keys.Add(ReferenceCacheKeys.BannerPlacementById(placementId.Value));
        }

        return RemoveAsync(memoryCache, redisCache, keys.ToArray());
    }
}
