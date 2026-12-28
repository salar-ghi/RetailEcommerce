using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using System.Xml;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

public sealed class SeoService : ISeoService
{
    public const string StorefrontOrigin = "https://bazarazad.shop";
    public const string ApiOrigin = "https://api.bazarazad.shop";
    public const string SiteName = "بازار آزاد";

    private const int CategoryPreviewProductLimit = 12;
    private const int HomePreviewCategoryLimit = 12;

    private static readonly XmlWriterSettings SitemapXmlSettings = new()
    {
        Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        Indent = true,
        OmitXmlDeclaration = false
    };

    private static readonly JsonSerializerOptions JsonLdOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private static readonly ConditionalWeakTable<IMemoryCache, CacheLockScope> CacheLocks = new();
    private static readonly CacheLockScope FallbackLockScope = new();

    private readonly IUnitOfWork _unitOfWork;
    private readonly IImageHelper _imageHelper;
    private readonly IMemoryCache? _memoryCache;
    private readonly IRedisCacheService? _redisCache;

    public SeoService(
        IUnitOfWork unitOfWork,
        IImageHelper imageHelper,
        IMemoryCache? memoryCache = null,
        IRedisCacheService? redisCache = null)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _imageHelper = imageHelper ?? throw new ArgumentNullException(nameof(imageHelper));
        _memoryCache = memoryCache;
        _redisCache = redisCache;
    }

    public async Task<string> GetSitemapXmlAsync(CancellationToken cancellationToken = default)
    {
        if (_memoryCache != null &&
            _memoryCache.TryGetValue<string>(SeoCacheKeys.SitemapXml, out var l1Xml) &&
            !string.IsNullOrWhiteSpace(l1Xml))
        {
            return l1Xml;
        }

        if (_redisCache != null)
        {
            var l2Xml = await _redisCache.GetCachedDataAsync<string>(SeoCacheKeys.SitemapXml);
            if (!string.IsNullOrWhiteSpace(l2Xml))
            {
                _memoryCache?.Set(SeoCacheKeys.SitemapXml, l2Xml, SeoCacheKeys.SitemapTtl);
                return l2Xml;
            }
        }

        var lockScope = GetLockScope();
        await lockScope.SitemapLock.WaitAsync(cancellationToken);
        try
        {
            if (_memoryCache != null &&
                _memoryCache.TryGetValue<string>(SeoCacheKeys.SitemapXml, out var l1AfterWait) &&
                !string.IsNullOrWhiteSpace(l1AfterWait))
            {
                return l1AfterWait;
            }

            if (_redisCache != null)
            {
                var l2AfterWait = await _redisCache.GetCachedDataAsync<string>(SeoCacheKeys.SitemapXml);
                if (!string.IsNullOrWhiteSpace(l2AfterWait))
                {
                    _memoryCache?.Set(SeoCacheKeys.SitemapXml, l2AfterWait, SeoCacheKeys.SitemapTtl);
                    return l2AfterWait;
                }
            }

            var xml = await BuildSitemapXmlAsync(cancellationToken);
            _memoryCache?.Set(SeoCacheKeys.SitemapXml, xml, SeoCacheKeys.SitemapTtl);
            if (_redisCache != null)
            {
                await _redisCache.SetCachedDataAsync(SeoCacheKeys.SitemapXml, xml, SeoCacheKeys.SitemapTtl);
            }

            return xml;
        }
        finally
        {
            lockScope.SitemapLock.Release();
        }
    }

    public async Task<SeoRenderResult> RenderPathAsync(string? path, CancellationToken cancellationToken = default)
    {
        var route = ParseStorefrontRoute(path);
        return route.Kind switch
        {
            StorefrontRouteKind.Home => await RenderHomeAsync(cancellationToken),
            StorefrontRouteKind.Offers => await RenderOffersAsync(cancellationToken),
            StorefrontRouteKind.Product => await RenderProductAsync(route.ProductId, cancellationToken),
            StorefrontRouteKind.Category => await RenderCategoryAsync(route.CategorySlug!, cancellationToken),
            _ => BuildNotFoundResult("صفحه مورد نظر یافت نشد")
        };
    }

    private async Task<string> BuildSitemapXmlAsync(CancellationToken cancellationToken)
    {
        const string sitemapNs = "http://www.sitemaps.org/schemas/sitemap/0.9";
        const string imageNs = "http://www.google.com/schemas/sitemap-image/1.1";

        // Minimal AsNoTracking projections with zero heavy joins
        var categories = await _unitOfWork.Categories
            .GetAll(c => !c.IsDeleted)
            .AsNoTracking()
            .OrderBy(c => c.Id)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.CreatedTime,
                c.ModifiedTime
            })
            .ToListAsync(cancellationToken);

        var products = await _unitOfWork.Products
            .GetAll(p => !p.IsDeleted &&
                         p.IsActive &&
                         (p.Status == null || p.Status != ProductStatus.Inactive))
            .AsNoTracking()
            .OrderByDescending(p => p.Id)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.CreatedTime,
                p.ModifiedTime,
                PrimaryImageUrl = p.Images
                    .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(i => i.IsPrimary)
                    .ThenBy(i => i.Id)
                    .Select(i => i.ImageUrl)
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        using var ms = new MemoryStream();
        using (var writer = XmlWriter.Create(ms, SitemapXmlSettings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("urlset", sitemapNs);
            writer.WriteAttributeString("xmlns", "image", null, imageNs);

            WriteSitemapUrl(writer, sitemapNs, $"{StorefrontOrigin}/", lastMod: null, changeFreq: "daily", priority: "1.0");
            WriteSitemapUrl(writer, sitemapNs, $"{StorefrontOrigin}/offers", lastMod: null, changeFreq: "daily", priority: "0.9");

            var seenCategoryUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var category in categories)
            {
                var slug = BuildCategorySlug(category.Name, category.Id);
                var loc = BuildCanonicalCategoryUrl(slug);
                if (!seenCategoryUrls.Add(loc))
                {
                    continue;
                }

                WriteSitemapUrl(
                    writer,
                    sitemapNs,
                    loc,
                    FormatIso8601Utc(category.CreatedTime, category.ModifiedTime),
                    "daily",
                    "0.85");
            }

            foreach (var product in products)
            {
                var loc = $"{StorefrontOrigin}/product/{product.Id.ToString(CultureInfo.InvariantCulture)}";
                var absoluteImageUrl = ResolveAbsoluteMediaUrl(product.PrimaryImageUrl);

                writer.WriteStartElement("url", sitemapNs);
                writer.WriteElementString("loc", sitemapNs, loc);
                writer.WriteElementString(
                    "lastmod",
                    sitemapNs,
                    FormatIso8601Utc(product.CreatedTime, product.ModifiedTime));
                writer.WriteElementString("changefreq", sitemapNs, "daily");
                writer.WriteElementString("priority", sitemapNs, "0.8");

                if (!string.IsNullOrWhiteSpace(absoluteImageUrl))
                {
                    writer.WriteStartElement("image", "image", imageNs);
                    writer.WriteElementString("image", "loc", imageNs, SanitizeXmlText(absoluteImageUrl));
                    writer.WriteElementString("image", "title", imageNs, SanitizeXmlText(product.Name));
                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
            }

            writer.WriteEndElement();
            writer.WriteEndDocument();
            writer.Flush();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteSitemapUrl(
        XmlWriter writer,
        string sitemapNs,
        string loc,
        string? lastMod,
        string changeFreq,
        string priority)
    {
        writer.WriteStartElement("url", sitemapNs);
        writer.WriteElementString("loc", sitemapNs, loc);
        if (!string.IsNullOrWhiteSpace(lastMod))
        {
            writer.WriteElementString("lastmod", sitemapNs, lastMod);
        }

        writer.WriteElementString("changefreq", sitemapNs, changeFreq);
        writer.WriteElementString("priority", sitemapNs, priority);
        writer.WriteEndElement();
    }

    private async Task<SeoRenderResult> RenderHomeAsync(CancellationToken cancellationToken)
    {
        var version = await ReferenceCacheHelper.GetVersionAsync(_memoryCache, _redisCache, SeoCacheKeys.RenderVersion);
        var cacheKey = SeoCacheKeys.HomeRender(version);

        return await GetOrCreateCachedRenderAsync(
            cacheKey,
            async ct =>
            {
                var allCategories = await LoadCategoryLookupAsync();
                var topCategories = allCategories
                    .Where(c => !c.ParentId.HasValue)
                    .OrderBy(c => c.Id)
                    .Take(HomePreviewCategoryLimit)
                    .ToList();

                var html = BuildHomeHtml(topCategories);
                return new SeoRenderResult(StatusCodes.Status200OK, html);
            },
            cancellationToken);
    }

    private async Task<SeoRenderResult> RenderOffersAsync(CancellationToken cancellationToken)
    {
        var version = await ReferenceCacheHelper.GetVersionAsync(_memoryCache, _redisCache, SeoCacheKeys.RenderVersion);
        var cacheKey = SeoCacheKeys.OffersRender(version);

        return await GetOrCreateCachedRenderAsync(
            cacheKey,
            _ => Task.FromResult(new SeoRenderResult(StatusCodes.Status200OK, BuildOffersHtml())),
            cancellationToken);
    }

    private async Task<SeoRenderResult> RenderProductAsync(long productId, CancellationToken cancellationToken)
    {
        if (productId <= 0)
        {
            return BuildNotFoundResult("محصول مورد نظر یافت نشد");
        }

        var cacheKey = SeoCacheKeys.ProductRender(productId);
        return await GetOrCreateCachedRenderAsync(
            cacheKey,
            async ct =>
            {
                var row = await _unitOfWork.Products
                    .GetAll(p => p.Id == productId &&
                                 !p.IsDeleted &&
                                 p.IsActive &&
                                 (p.Status == null || p.Status != ProductStatus.Inactive))
                    .AsNoTracking()
                    .Select(p => new
                    {
                        p.Id,
                        p.Name,
                        p.Description,
                        p.CategoryId,
                        CategoryName = p.Category != null ? p.Category.Name : string.Empty,
                        BrandName = p.Brand != null ? p.Brand.Name : null,
                        p.PricingStrategy,
                        p.WarrantyName,
                        p.WarrantyDurationMonths,
                        p.Availability,
                        StockQuantity = p.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                            ? (p.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                            : (p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0),
                        HasStockTrackedBatches = p.Batches.Any(b => !b.IsDeleted && b.Quantity > 0),
                        Rating = p.Reviews
                            .Where(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved)
                            .Select(r => (decimal?)r.Rating)
                            .Average() ?? 0m,
                        ReviewCount = p.Reviews
                            .Count(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved),
                        Images = p.Images
                            .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                            .OrderByDescending(i => i.IsPrimary)
                            .ThenBy(i => i.Id)
                            .Select(i => i.ImageUrl)
                            .Take(5)
                            .ToList(),
                        IntroTexts = p.ContentBlocks
                            .Where(block => !block.IsDeleted && block.Text != null && block.Text != "")
                            .OrderBy(block => block.SortOrder)
                            .ThenBy(block => block.Id)
                            .Select(block => block.Text)
                            .Take(2)
                            .ToList(),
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
                            .ToList()
                    })
                    .FirstOrDefaultAsync(ct);

                if (row == null)
                {
                    return BuildNotFoundResult("محصول مورد نظر یافت نشد");
                }

                var strategy = ProductPricingCalculator.NormalizeStrategy(row.PricingStrategy);
                var resolvedDiscount = ProductPricingCalculator.ResolveDiscount(strategy, row.Batches);
                var resolvedPrice = ProductPricingCalculator.ResolveDisplayPrice(strategy, row.Batches);

                var currentPriceToman = resolvedDiscount is not null
                    ? resolvedDiscount.DiscountPrice
                    : resolvedPrice;
                decimal? oldPriceToman = resolvedDiscount is not null && resolvedDiscount.OriginalPrice > resolvedDiscount.DiscountPrice
                    ? resolvedDiscount.OriginalPrice
                    : null;

                var isInStock = ProductStockHelper.ComputeIsInStock(
                    row.Availability,
                    row.StockQuantity,
                    row.HasStockTrackedBatches);

                var imageUrls = row.Images
                    .Select(ResolveAbsoluteMediaUrl)
                    .Where(url => !string.IsNullOrWhiteSpace(url))
                    .Select(url => url!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var introSummary = ProductContentBlockHelper.BuildIntroSummaryFromTexts(
                    row.IntroTexts,
                    row.Description,
                    maxLength: 200);

                var warrantyLabel = ProductWarrantyHelper.BuildWarrantyLabel(
                    row.WarrantyName,
                    row.WarrantyDurationMonths);

                var categoryChain = await BuildCategoryBreadcrumbChainAsync(row.CategoryId);
                if (categoryChain.Count == 0 && row.CategoryId > 0 && !string.IsNullOrWhiteSpace(row.CategoryName))
                {
                    categoryChain.Add(new CategoryBreadcrumbItem(
                        row.CategoryId,
                        row.CategoryName,
                        BuildCategorySlug(row.CategoryName, row.CategoryId)));
                }

                var html = BuildProductHtml(
                    new ProductSeoModel(
                        Id: row.Id,
                        Name: row.Name,
                        Description: introSummary,
                        BrandName: row.BrandName,
                        CategoryChain: categoryChain,
                        ImageUrls: imageUrls,
                        CurrentPriceToman: currentPriceToman,
                        OldPriceToman: oldPriceToman,
                        IsInStock: isInStock,
                        WarrantyLabel: warrantyLabel,
                        Rating: Math.Round(row.Rating, 2, MidpointRounding.AwayFromZero),
                        ReviewCount: row.ReviewCount));

                return new SeoRenderResult(StatusCodes.Status200OK, html);
            },
            cancellationToken);
    }

    private async Task<SeoRenderResult> RenderCategoryAsync(string categorySlug, CancellationToken cancellationToken)
    {
        var allCategories = await LoadCategoryLookupAsync();
        var (matchedCategory, categoryIds) = CategorySlugResolver.Resolve(allCategories, categorySlug);
        if (matchedCategory == null || categoryIds.Count == 0)
        {
            return BuildNotFoundResult("دسته‌بندی مورد نظر یافت نشد");
        }

        var canonicalSlug = BuildCategorySlug(matchedCategory.Name, matchedCategory.Id);
        var version = await ReferenceCacheHelper.GetVersionAsync(_memoryCache, _redisCache, SeoCacheKeys.RenderVersion);
        var cacheKey = SeoCacheKeys.CategoryRender(version, Uri.EscapeDataString(canonicalSlug));

        return await GetOrCreateCachedRenderAsync(
            cacheKey,
            async ct =>
            {
                var productsQuery = _unitOfWork.Products
                    .GetAll(p => !p.IsDeleted &&
                                 p.IsActive &&
                                 (p.Status == null || p.Status != ProductStatus.Inactive) &&
                                 categoryIds.Contains(p.CategoryId))
                    .AsNoTracking();

                var totalProducts = await productsQuery.CountAsync(ct);

                var previewRows = await productsQuery
                    .OrderByDescending(p => p.CreatedTime)
                    .ThenByDescending(p => p.Id)
                    .Take(CategoryPreviewProductLimit)
                    .Select(p => new
                    {
                        p.Id,
                        p.Name,
                        p.PricingStrategy,
                        PrimaryImageUrl = p.Images
                            .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                            .OrderByDescending(i => i.IsPrimary)
                            .ThenBy(i => i.Id)
                            .Select(i => i.ImageUrl)
                            .FirstOrDefault(),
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
                            .ToList()
                    })
                    .ToListAsync(ct);

                var previewItems = previewRows
                    .Select(row =>
                    {
                        var strategy = ProductPricingCalculator.NormalizeStrategy(row.PricingStrategy);
                        var discount = ProductPricingCalculator.ResolveDiscount(strategy, row.Batches);
                        var price = discount?.DiscountPrice ?? ProductPricingCalculator.ResolveDisplayPrice(strategy, row.Batches);
                        return new CategoryProductPreviewItem(
                            row.Id,
                            row.Name,
                            price,
                            ResolveAbsoluteMediaUrl(row.PrimaryImageUrl));
                    })
                    .ToList();

                var categoryChain = BuildCategoryBreadcrumbChainFromLookup(allCategories, matchedCategory.Id);
                var subCategories = allCategories
                    .Where(c => c.ParentId == matchedCategory.Id)
                    .OrderBy(c => c.Name)
                    .Select(c => new CategoryBreadcrumbItem(c.Id, c.Name, BuildCategorySlug(c.Name, c.Id)))
                    .ToList();

                var html = BuildCategoryHtml(
                    matchedCategory,
                    canonicalSlug,
                    ResolveAbsoluteMediaUrl(matchedCategory.ImageUrl),
                    categoryChain,
                    subCategories,
                    previewItems,
                    totalProducts);

                return new SeoRenderResult(StatusCodes.Status200OK, html);
            },
            cancellationToken);
    }

    private async Task<SeoRenderResult> GetOrCreateCachedRenderAsync(
        string cacheKey,
        Func<CancellationToken, Task<SeoRenderResult>> factory,
        CancellationToken cancellationToken)
    {
        if (_memoryCache != null &&
            _memoryCache.TryGetValue<SeoRenderResult>(cacheKey, out var l1Result) &&
            l1Result is not null)
        {
            return l1Result;
        }

        if (_redisCache != null)
        {
            var l2Html = await _redisCache.GetCachedDataAsync<string>(cacheKey);
            if (!string.IsNullOrWhiteSpace(l2Html))
            {
                var result = new SeoRenderResult(StatusCodes.Status200OK, l2Html);
                _memoryCache?.Set(cacheKey, result, SeoCacheKeys.RenderTtl);
                return result;
            }
        }

        var lockScope = GetLockScope();
        var keyLock = lockScope.RenderLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(cancellationToken);
        try
        {
            if (_memoryCache != null &&
                _memoryCache.TryGetValue<SeoRenderResult>(cacheKey, out var l1AfterWait) &&
                l1AfterWait is not null)
            {
                return l1AfterWait;
            }

            if (_redisCache != null)
            {
                var l2AfterWait = await _redisCache.GetCachedDataAsync<string>(cacheKey);
                if (!string.IsNullOrWhiteSpace(l2AfterWait))
                {
                    var cached = new SeoRenderResult(StatusCodes.Status200OK, l2AfterWait);
                    _memoryCache?.Set(cacheKey, cached, SeoCacheKeys.RenderTtl);
                    return cached;
                }
            }

            var generated = await factory(cancellationToken);
            if (generated.StatusCode == StatusCodes.Status200OK && !string.IsNullOrWhiteSpace(generated.Html))
            {
                _memoryCache?.Set(cacheKey, generated, SeoCacheKeys.RenderTtl);
                if (_redisCache != null)
                {
                    await _redisCache.SetCachedDataAsync(cacheKey, generated.Html, SeoCacheKeys.RenderTtl);
                }
            }

            return generated;
        }
        finally
        {
            keyLock.Release();
        }
    }

    private Task<List<CategoryLookupItem>> LoadCategoryLookupAsync()
    {
        return ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.CategoriesLookup,
            () => _unitOfWork.Categories
                .GetAll(c => !c.IsDeleted)
                .AsNoTracking()
                .Select(c => new CategoryLookupItem(
                    c.Id,
                    c.Name,
                    c.Description,
                    c.ParentId,
                    c.ImageUrl,
                    c.CreatedTime))
                .ToListAsync(),
            _memoryCache,
            _redisCache);
    }

    private async Task<List<CategoryBreadcrumbItem>> BuildCategoryBreadcrumbChainAsync(int categoryId)
    {
        if (categoryId <= 0)
        {
            return new List<CategoryBreadcrumbItem>();
        }

        var allCategories = await LoadCategoryLookupAsync();
        return BuildCategoryBreadcrumbChainFromLookup(allCategories, categoryId);
    }

    private static List<CategoryBreadcrumbItem> BuildCategoryBreadcrumbChainFromLookup(
        IReadOnlyList<CategoryLookupItem> allCategories,
        int categoryId)
    {
        var byId = allCategories.ToDictionary(c => c.Id);
        var chain = new List<CategoryBreadcrumbItem>();
        var visited = new HashSet<int>();
        var currentId = (int?)categoryId;

        while (currentId.HasValue && visited.Add(currentId.Value) && byId.TryGetValue(currentId.Value, out var cat))
        {
            chain.Add(new CategoryBreadcrumbItem(cat.Id, cat.Name, BuildCategorySlug(cat.Name, cat.Id)));
            currentId = cat.ParentId;
        }

        chain.Reverse();
        return chain;
    }

    private static string BuildProductHtml(ProductSeoModel model)
    {
        var productUrl = $"{StorefrontOrigin}/product/{model.Id.ToString(CultureInfo.InvariantCulture)}";
        var title = $"خرید و قیمت {model.Name} | {SiteName}";
        var metaDescription = !string.IsNullOrWhiteSpace(model.Description)
            ? $"{model.Description} | خرید با بهترین قیمت از {SiteName}"
            : $"خرید اینترنتی و مشاهده مشخصات {model.Name} با بهترین قیمت و ضمانت اصالت کالا در فروشگاه اینترنتی {SiteName}.";

        var primaryImage = model.ImageUrls.FirstOrDefault();
        var priceTomanRounded = Math.Round(Math.Max(0m, model.CurrentPriceToman), 0, MidpointRounding.AwayFromZero);
        var priceTomanText = priceTomanRounded.ToString("0", CultureInfo.InvariantCulture);
        var priceTomanFormatted = priceTomanRounded.ToString("N0", CultureInfo.InvariantCulture);
        var priceIrr = (long)Math.Round(Math.Max(0m, model.CurrentPriceToman) * FinanceMoney.RialsPerToman, 0, MidpointRounding.AwayFromZero);
        var availabilityMeta = model.IsInStock ? "instock" : "outofstock";
        var availabilitySchema = model.IsInStock ? "https://schema.org/InStock" : "https://schema.org/OutOfStock";

        var productSchema = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Product",
            ["name"] = model.Name,
            ["description"] = metaDescription,
            ["sku"] = model.Id.ToString(CultureInfo.InvariantCulture),
            ["mpn"] = model.Id.ToString(CultureInfo.InvariantCulture),
            ["url"] = productUrl
        };

        if (model.ImageUrls.Count > 0)
        {
            productSchema["image"] = model.ImageUrls;
        }

        if (!string.IsNullOrWhiteSpace(model.BrandName))
        {
            productSchema["brand"] = new Dictionary<string, object?>
            {
                ["@type"] = "Brand",
                ["name"] = model.BrandName
            };
        }

        if (model.CategoryChain.Count > 0)
        {
            productSchema["category"] = model.CategoryChain[^1].Name;
        }

        productSchema["offers"] = new Dictionary<string, object?>
        {
            ["@type"] = "Offer",
            ["url"] = productUrl,
            ["priceCurrency"] = "IRR",
            ["price"] = priceIrr,
            ["availability"] = availabilitySchema,
            ["itemCondition"] = "https://schema.org/NewCondition",
            ["seller"] = new Dictionary<string, object?>
            {
                ["@type"] = "Organization",
                ["name"] = SiteName,
                ["url"] = StorefrontOrigin
            }
        };

        if (model.ReviewCount > 0 && model.Rating > 0m)
        {
            productSchema["aggregateRating"] = new Dictionary<string, object?>
            {
                ["@type"] = "AggregateRating",
                ["ratingValue"] = model.Rating,
                ["reviewCount"] = model.ReviewCount,
                ["bestRating"] = 5,
                ["worstRating"] = 1
            };
        }

        var breadcrumbItems = new List<Dictionary<string, object?>>
        {
            CreateBreadcrumbListItem(1, SiteName, $"{StorefrontOrigin}/")
        };
        var position = 2;
        foreach (var cat in model.CategoryChain)
        {
            breadcrumbItems.Add(CreateBreadcrumbListItem(position++, cat.Name, BuildCanonicalCategoryUrl(cat.Slug)));
        }
        breadcrumbItems.Add(CreateBreadcrumbListItem(position, model.Name, productUrl));

        var breadcrumbSchema = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "BreadcrumbList",
            ["itemListElement"] = breadcrumbItems
        };

        var sb = new StringBuilder(2048);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"fa\" dir=\"rtl\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\" />");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
        sb.Append("  <title>").Append(Html(title)).AppendLine("</title>");
        AppendMetaName(sb, "description", metaDescription);
        AppendMetaName(sb, "robots", "index, follow");
        sb.Append("  <link rel=\"canonical\" href=\"").Append(Html(productUrl)).AppendLine("\" />");

        // OpenGraph
        AppendMetaProperty(sb, "og:type", "product");
        AppendMetaProperty(sb, "og:site_name", SiteName);
        AppendMetaProperty(sb, "og:locale", "fa_IR");
        AppendMetaProperty(sb, "og:title", title);
        AppendMetaProperty(sb, "og:description", metaDescription);
        AppendMetaProperty(sb, "og:url", productUrl);
        if (!string.IsNullOrWhiteSpace(primaryImage))
        {
            AppendMetaProperty(sb, "og:image", primaryImage);
            AppendMetaProperty(sb, "og:image:alt", model.Name);
        }
        AppendMetaProperty(sb, "product:price:amount", priceTomanText);
        AppendMetaProperty(sb, "product:price:currency", "IRT");
        AppendMetaProperty(sb, "product:availability", availabilityMeta);

        // Twitter Card
        AppendMetaName(sb, "twitter:card", !string.IsNullOrWhiteSpace(primaryImage) ? "summary_large_image" : "summary");
        AppendMetaName(sb, "twitter:title", title);
        AppendMetaName(sb, "twitter:description", metaDescription);
        if (!string.IsNullOrWhiteSpace(primaryImage))
        {
            AppendMetaName(sb, "twitter:image", primaryImage);
        }

        // Torob / Emalls Meta Tags
        AppendMetaName(sb, "product_id", model.Id.ToString(CultureInfo.InvariantCulture));
        AppendMetaName(sb, "product_name", model.Name);
        AppendMetaName(sb, "product_price", priceTomanText);
        if (model.OldPriceToman.HasValue && model.OldPriceToman.Value > model.CurrentPriceToman)
        {
            var oldPriceText = Math.Round(model.OldPriceToman.Value, 0, MidpointRounding.AwayFromZero)
                .ToString("0", CultureInfo.InvariantCulture);
            AppendMetaName(sb, "product_old_price", oldPriceText);
        }
        AppendMetaName(sb, "availability", availabilityMeta);
        if (!string.IsNullOrWhiteSpace(model.WarrantyLabel))
        {
            AppendMetaName(sb, "guarantee", model.WarrantyLabel);
        }

        sb.Append("  <script type=\"application/ld+json\">").Append(SerializeJsonLd(productSchema)).AppendLine("</script>");
        sb.Append("  <script type=\"application/ld+json\">").Append(SerializeJsonLd(breadcrumbSchema)).AppendLine("</script>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <header>");
        sb.Append("    <nav aria-label=\"breadcrumb\"><a href=\"").Append(StorefrontOrigin).Append("/\">").Append(Html(SiteName)).Append("</a>");
        foreach (var cat in model.CategoryChain)
        {
            sb.Append(" / <a href=\"").Append(Html(BuildCanonicalCategoryUrl(cat.Slug))).Append("\">").Append(Html(cat.Name)).Append("</a>");
        }
        sb.AppendLine("</nav>");
        sb.AppendLine("  </header>");
        sb.AppendLine("  <main>");
        sb.AppendLine("    <article>");
        sb.Append("      <h1>").Append(Html(model.Name)).AppendLine("</h1>");
        if (model.CategoryChain.Count > 0)
        {
            var leafCategory = model.CategoryChain[^1];
            sb.Append("      <p>دسته‌بندی: <a href=\"").Append(Html(BuildCanonicalCategoryUrl(leafCategory.Slug))).Append("\">")
              .Append(Html(leafCategory.Name)).AppendLine("</a></p>");
        }
        if (!string.IsNullOrWhiteSpace(model.BrandName))
        {
            sb.Append("      <p>برند: ").Append(Html(model.BrandName)).AppendLine("</p>");
        }
        if (!string.IsNullOrWhiteSpace(primaryImage))
        {
            sb.Append("      <img src=\"").Append(Html(primaryImage)).Append("\" alt=\"").Append(Html(model.Name)).AppendLine("\" />");
        }
        sb.Append("      <p>وضعیت موجودی: ").Append(model.IsInStock ? "موجود" : "ناموجود").AppendLine("</p>");
        if (priceTomanRounded > 0)
        {
            sb.Append("      <p>قیمت: <strong>").Append(Html(priceTomanFormatted)).AppendLine(" تومان</strong></p>");
            if (model.OldPriceToman.HasValue && model.OldPriceToman.Value > model.CurrentPriceToman)
            {
                var oldFormatted = Math.Round(model.OldPriceToman.Value, 0, MidpointRounding.AwayFromZero)
                    .ToString("N0", CultureInfo.InvariantCulture);
                sb.Append("      <p>قیمت قبل از تخفیف: <del>").Append(Html(oldFormatted)).AppendLine(" تومان</del></p>");
            }
        }
        if (!string.IsNullOrWhiteSpace(model.WarrantyLabel))
        {
            sb.Append("      <p>گارانتی: ").Append(Html(model.WarrantyLabel)).AppendLine("</p>");
        }
        sb.Append("      <p>").Append(Html(model.Description ?? metaDescription)).AppendLine("</p>");
        sb.Append("      <p><a href=\"").Append(Html(productUrl)).AppendLine("\">مشاهده صفحه محصول در بازار آزاد</a></p>");
        sb.AppendLine("    </article>");
        sb.AppendLine("  </main>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    private static string BuildCategoryHtml(
        CategoryLookupItem category,
        string canonicalSlug,
        string? categoryImageUrl,
        IReadOnlyList<CategoryBreadcrumbItem> categoryChain,
        IReadOnlyList<CategoryBreadcrumbItem> subCategories,
        IReadOnlyList<CategoryProductPreviewItem> products,
        int totalProducts)
    {
        var categoryUrl = BuildCanonicalCategoryUrl(canonicalSlug);
        var title = $"خرید و قیمت انواع {category.Name} | {SiteName}";
        var shortDesc = !string.IsNullOrWhiteSpace(category.Description)
            ? category.Description.Trim()
            : $"مشاهده، بررسی و خرید آنلاین انواع {category.Name} با بهترین قیمت و ضمانت اصالت کالا در فروشگاه اینترنتی {SiteName}.";

        var collectionSchema = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "CollectionPage",
            ["name"] = title,
            ["description"] = shortDesc,
            ["url"] = categoryUrl,
            ["mainEntity"] = new Dictionary<string, object?>
            {
                ["@type"] = "ItemList",
                ["numberOfItems"] = totalProducts,
                ["itemListElement"] = products.Select((p, index) => new Dictionary<string, object?>
                {
                    ["@type"] = "ListItem",
                    ["position"] = index + 1,
                    ["url"] = $"{StorefrontOrigin}/product/{p.Id.ToString(CultureInfo.InvariantCulture)}",
                    ["name"] = p.Name
                }).ToList()
            }
        };

        var breadcrumbItems = new List<Dictionary<string, object?>>
        {
            CreateBreadcrumbListItem(1, SiteName, $"{StorefrontOrigin}/")
        };
        var position = 2;
        foreach (var item in categoryChain)
        {
            breadcrumbItems.Add(CreateBreadcrumbListItem(position++, item.Name, BuildCanonicalCategoryUrl(item.Slug)));
        }

        var breadcrumbSchema = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "BreadcrumbList",
            ["itemListElement"] = breadcrumbItems
        };

        var sb = new StringBuilder(2048);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"fa\" dir=\"rtl\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\" />");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
        sb.Append("  <title>").Append(Html(title)).AppendLine("</title>");
        AppendMetaName(sb, "description", shortDesc);
        AppendMetaName(sb, "robots", "index, follow");
        sb.Append("  <link rel=\"canonical\" href=\"").Append(Html(categoryUrl)).AppendLine("\" />");

        AppendMetaProperty(sb, "og:type", "website");
        AppendMetaProperty(sb, "og:site_name", SiteName);
        AppendMetaProperty(sb, "og:locale", "fa_IR");
        AppendMetaProperty(sb, "og:title", title);
        AppendMetaProperty(sb, "og:description", shortDesc);
        AppendMetaProperty(sb, "og:url", categoryUrl);
        if (!string.IsNullOrWhiteSpace(categoryImageUrl))
        {
            AppendMetaProperty(sb, "og:image", categoryImageUrl);
        }

        AppendMetaName(sb, "twitter:card", !string.IsNullOrWhiteSpace(categoryImageUrl) ? "summary_large_image" : "summary");
        AppendMetaName(sb, "twitter:title", title);
        AppendMetaName(sb, "twitter:description", shortDesc);
        if (!string.IsNullOrWhiteSpace(categoryImageUrl))
        {
            AppendMetaName(sb, "twitter:image", categoryImageUrl);
        }

        sb.Append("  <script type=\"application/ld+json\">").Append(SerializeJsonLd(collectionSchema)).AppendLine("</script>");
        sb.Append("  <script type=\"application/ld+json\">").Append(SerializeJsonLd(breadcrumbSchema)).AppendLine("</script>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <header>");
        sb.Append("    <nav aria-label=\"breadcrumb\"><a href=\"").Append(StorefrontOrigin).Append("/\">").Append(Html(SiteName)).Append("</a>");
        foreach (var item in categoryChain)
        {
            sb.Append(" / <a href=\"").Append(Html(BuildCanonicalCategoryUrl(item.Slug))).Append("\">").Append(Html(item.Name)).Append("</a>");
        }
        sb.AppendLine("</nav>");
        sb.AppendLine("  </header>");
        sb.AppendLine("  <main>");
        sb.Append("    <h1>خرید و قیمت انواع ").Append(Html(category.Name)).AppendLine("</h1>");
        sb.Append("    <p>").Append(Html(shortDesc)).AppendLine("</p>");

        if (subCategories.Count > 0)
        {
            sb.AppendLine("    <section aria-label=\"زیر دسته‌ها\">");
            sb.AppendLine("      <ul>");
            foreach (var sub in subCategories)
            {
                sb.Append("        <li><a href=\"").Append(Html(BuildCanonicalCategoryUrl(sub.Slug))).Append("\">")
                  .Append(Html(sub.Name)).AppendLine("</a></li>");
            }
            sb.AppendLine("      </ul>");
            sb.AppendLine("    </section>");
        }

        if (products.Count > 0)
        {
            sb.AppendLine("    <section aria-label=\"محصولات\">");
            sb.AppendLine("      <ul>");
            foreach (var product in products)
            {
                var pUrl = $"{StorefrontOrigin}/product/{product.Id.ToString(CultureInfo.InvariantCulture)}";
                sb.Append("        <li><a href=\"").Append(Html(pUrl)).Append("\">").Append(Html(product.Name)).Append("</a>");
                if (product.PriceToman > 0)
                {
                    var rounded = Math.Round(product.PriceToman, 0, MidpointRounding.AwayFromZero)
                        .ToString("N0", CultureInfo.InvariantCulture);
                    sb.Append(" - ").Append(Html(rounded)).Append(" تومان");
                }
                sb.AppendLine("</li>");
            }
            sb.AppendLine("      </ul>");
            sb.AppendLine("    </section>");
        }

        sb.AppendLine("  </main>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    private static string BuildHomeHtml(IReadOnlyList<CategoryLookupItem> topCategories)
    {
        const string title = $"فروشگاه اینترنتی {SiteName} | خرید آنلاین با بهترین قیمت";
        const string description = $"فروشگاه اینترنتی {SiteName} — خرید آنلاین کالای دیجیتال، موبایل، عطر و ادکلن، لوازم خانه و ورزش با بهترین قیمت و ارسال سریع.";
        var homeUrl = $"{StorefrontOrigin}/";

        var websiteSchema = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "WebSite",
            ["name"] = SiteName,
            ["url"] = homeUrl
        };

        var orgSchema = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Organization",
            ["name"] = SiteName,
            ["url"] = homeUrl
        };

        var sb = new StringBuilder(1536);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"fa\" dir=\"rtl\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\" />");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
        sb.Append("  <title>").Append(Html(title)).AppendLine("</title>");
        AppendMetaName(sb, "description", description);
        AppendMetaName(sb, "robots", "index, follow");
        sb.Append("  <link rel=\"canonical\" href=\"").Append(homeUrl).AppendLine("\" />");

        AppendMetaProperty(sb, "og:type", "website");
        AppendMetaProperty(sb, "og:site_name", SiteName);
        AppendMetaProperty(sb, "og:locale", "fa_IR");
        AppendMetaProperty(sb, "og:title", title);
        AppendMetaProperty(sb, "og:description", description);
        AppendMetaProperty(sb, "og:url", homeUrl);

        AppendMetaName(sb, "twitter:card", "summary");
        AppendMetaName(sb, "twitter:title", title);
        AppendMetaName(sb, "twitter:description", description);

        sb.Append("  <script type=\"application/ld+json\">").Append(SerializeJsonLd(websiteSchema)).AppendLine("</script>");
        sb.Append("  <script type=\"application/ld+json\">").Append(SerializeJsonLd(orgSchema)).AppendLine("</script>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <main>");
        sb.Append("    <h1>فروشگاه اینترنتی ").Append(Html(SiteName)).AppendLine("</h1>");
        sb.Append("    <p>").Append(Html(description)).AppendLine("</p>");
        sb.Append("    <p><a href=\"").Append(StorefrontOrigin).AppendLine("/offers\">پیشنهادها و تخفیف‌های ویژه</a></p>");
        if (topCategories.Count > 0)
        {
            sb.AppendLine("    <nav aria-label=\"دسته‌بندی‌ها\">");
            sb.AppendLine("      <ul>");
            foreach (var category in topCategories)
            {
                var slug = BuildCategorySlug(category.Name, category.Id);
                sb.Append("        <li><a href=\"").Append(Html(BuildCanonicalCategoryUrl(slug))).Append("\">")
                  .Append(Html(category.Name)).AppendLine("</a></li>");
            }
            sb.AppendLine("      </ul>");
            sb.AppendLine("    </nav>");
        }
        sb.AppendLine("  </main>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    private static string BuildOffersHtml()
    {
        const string title = $"پیشنهادها و تخفیف‌های ویژه | {SiteName}";
        const string description = $"جدیدترین تخفیف‌ها و پیشنهادهای شگفت‌انگیز فروشگاه اینترنتی {SiteName}.";
        var offersUrl = $"{StorefrontOrigin}/offers";

        var breadcrumbSchema = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "BreadcrumbList",
            ["itemListElement"] = new List<Dictionary<string, object?>>
            {
                CreateBreadcrumbListItem(1, SiteName, $"{StorefrontOrigin}/"),
                CreateBreadcrumbListItem(2, "پیشنهادهای ویژه", offersUrl)
            }
        };

        var sb = new StringBuilder(1024);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"fa\" dir=\"rtl\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\" />");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
        sb.Append("  <title>").Append(Html(title)).AppendLine("</title>");
        AppendMetaName(sb, "description", description);
        AppendMetaName(sb, "robots", "index, follow");
        sb.Append("  <link rel=\"canonical\" href=\"").Append(offersUrl).AppendLine("\" />");

        AppendMetaProperty(sb, "og:type", "website");
        AppendMetaProperty(sb, "og:site_name", SiteName);
        AppendMetaProperty(sb, "og:locale", "fa_IR");
        AppendMetaProperty(sb, "og:title", title);
        AppendMetaProperty(sb, "og:description", description);
        AppendMetaProperty(sb, "og:url", offersUrl);

        AppendMetaName(sb, "twitter:card", "summary");
        AppendMetaName(sb, "twitter:title", title);
        AppendMetaName(sb, "twitter:description", description);

        sb.Append("  <script type=\"application/ld+json\">").Append(SerializeJsonLd(breadcrumbSchema)).AppendLine("</script>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <main>");
        sb.Append("    <h1>").Append(Html(title)).AppendLine("</h1>");
        sb.Append("    <p>").Append(Html(description)).AppendLine("</p>");
        sb.Append("    <p><a href=\"").Append(StorefrontOrigin).Append("/\">بازگشت به صفحه اصلی ").Append(Html(SiteName)).AppendLine("</a></p>");
        sb.AppendLine("  </main>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    private static SeoRenderResult BuildNotFoundResult(string message)
    {
        var title = $"{message} | {SiteName}";
        var sb = new StringBuilder(512);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"fa\" dir=\"rtl\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\" />");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
        sb.Append("  <title>").Append(Html(title)).AppendLine("</title>");
        sb.AppendLine("  <meta name=\"robots\" content=\"noindex\" />");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <main>");
        sb.Append("    <h1>").Append(Html(message)).AppendLine("</h1>");
        sb.Append("    <p><a href=\"").Append(StorefrontOrigin).Append("/\">بازگشت به صفحه اصلی ").Append(Html(SiteName)).AppendLine("</a></p>");
        sb.AppendLine("  </main>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return new SeoRenderResult(StatusCodes.Status404NotFound, sb.ToString());
    }

    private static StorefrontRoute ParseStorefrontRoute(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return new StorefrontRoute(StorefrontRouteKind.Home);
        }

        var working = rawPath.Trim();
        if (Uri.TryCreate(working, UriKind.Absolute, out var absolute))
        {
            working = absolute.AbsolutePath;
        }

        var hashIdx = working.IndexOf('#');
        if (hashIdx >= 0)
        {
            working = working[..hashIdx];
        }

        var queryIdx = working.IndexOf('?');
        if (queryIdx >= 0)
        {
            working = working[..queryIdx];
        }

        working = working.Trim();
        if (!working.StartsWith('/'))
        {
            working = "/" + working;
        }

        if (working == "/")
        {
            return new StorefrontRoute(StorefrontRouteKind.Home);
        }

        var trimmed = working.Trim('/');
        var segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return new StorefrontRoute(StorefrontRouteKind.Home);
        }

        if (segments.Length == 1 && segments[0].Equals("offers", StringComparison.OrdinalIgnoreCase))
        {
            return new StorefrontRoute(StorefrontRouteKind.Offers);
        }

        if (segments.Length == 2 && segments[0].Equals("product", StringComparison.OrdinalIgnoreCase))
        {
            return long.TryParse(segments[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var productId) && productId > 0
                ? new StorefrontRoute(StorefrontRouteKind.Product, ProductId: productId)
                : new StorefrontRoute(StorefrontRouteKind.NotFound);
        }

        if (segments.Length == 2 && segments[0].Equals("category", StringComparison.OrdinalIgnoreCase))
        {
            var slug = segments[1].Trim();
            return string.IsNullOrWhiteSpace(slug)
                ? new StorefrontRoute(StorefrontRouteKind.NotFound)
                : new StorefrontRoute(StorefrontRouteKind.Category, CategorySlug: slug);
        }

        return new StorefrontRoute(StorefrontRouteKind.NotFound);
    }

    private string? ResolveAbsoluteMediaUrl(string? rawImageUrl)
    {
        if (string.IsNullOrWhiteSpace(rawImageUrl))
        {
            return null;
        }

        var trimmed = rawImageUrl.Trim();
        if (_imageHelper.IsBase64ImagePayload(trimmed) ||
            trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var normalized = _imageHelper.NormalizeMediaPath(trimmed);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        if (Uri.TryCreate(normalized, UriKind.Absolute, out var absoluteUri) &&
            (absoluteUri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             absoluteUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            return absoluteUri.AbsoluteUri;
        }

        var combined = $"{ApiOrigin}/{normalized.TrimStart('/')}";
        return Uri.TryCreate(combined, UriKind.Absolute, out var constructed)
            ? constructed.AbsoluteUri
            : combined;
    }

    private CacheLockScope GetLockScope()
    {
        return _memoryCache is not null
            ? CacheLocks.GetValue(_memoryCache, static _ => new CacheLockScope())
            : FallbackLockScope;
    }

    private static string BuildCategorySlug(string? name, int fallbackId)
    {
        var slug = CategorySlugResolver.ToSlug(name);
        return string.IsNullOrWhiteSpace(slug)
            ? fallbackId.ToString(CultureInfo.InvariantCulture)
            : slug;
    }

    private static string BuildCanonicalCategoryUrl(string slug)
    {
        return $"{StorefrontOrigin}/category/{Uri.EscapeDataString(slug)}";
    }

    private static string FormatIso8601Utc(DateTime createdTime, DateTime modifiedTime)
    {
        var effective = modifiedTime != default && modifiedTime >= createdTime
            ? modifiedTime
            : createdTime;

        if (effective == default)
        {
            effective = DateTime.UtcNow;
        }

        var utc = effective.Kind == DateTimeKind.Local
            ? effective.ToUniversalTime()
            : DateTime.SpecifyKind(effective, DateTimeKind.Utc);

        return utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
    }

    private static string SanitizeXmlText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                sb.Append(ch);
                sb.Append(value[i + 1]);
                i++;
                continue;
            }

            if (XmlConvert.IsXmlChar(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private static string Html(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static void AppendMetaName(StringBuilder sb, string name, string content)
    {
        sb.Append("  <meta name=\"").Append(Html(name))
          .Append("\" content=\"").Append(Html(content))
          .AppendLine("\" />");
    }

    private static void AppendMetaProperty(StringBuilder sb, string property, string content)
    {
        sb.Append("  <meta property=\"").Append(Html(property))
          .Append("\" content=\"").Append(Html(content))
          .AppendLine("\" />");
    }

    private static Dictionary<string, object?> CreateBreadcrumbListItem(int position, string name, string itemUrl)
    {
        return new Dictionary<string, object?>
        {
            ["@type"] = "ListItem",
            ["position"] = position,
            ["name"] = name,
            ["item"] = itemUrl
        };
    }

    private static string SerializeJsonLd<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, JsonLdOptions);
        return json
            .Replace("<", "\\u003c", StringComparison.Ordinal)
            .Replace(">", "\\u003e", StringComparison.Ordinal);
    }

    private sealed class CacheLockScope
    {
        public SemaphoreSlim SitemapLock { get; } = new(1, 1);
        public ConcurrentDictionary<string, SemaphoreSlim> RenderLocks { get; } =
            new(StringComparer.OrdinalIgnoreCase);
    }

    private enum StorefrontRouteKind : byte
    {
        NotFound = 0,
        Home = 1,
        Offers = 2,
        Product = 3,
        Category = 4
    }

    private sealed record StorefrontRoute(
        StorefrontRouteKind Kind,
        long ProductId = 0,
        string? CategorySlug = null);

    private sealed record CategoryBreadcrumbItem(int Id, string Name, string Slug);

    private sealed record CategoryProductPreviewItem(
        long Id,
        string Name,
        decimal PriceToman,
        string? ImageUrl);

    private sealed record ProductSeoModel(
        long Id,
        string Name,
        string? Description,
        string? BrandName,
        IReadOnlyList<CategoryBreadcrumbItem> CategoryChain,
        IReadOnlyList<string> ImageUrls,
        decimal CurrentPriceToman,
        decimal? OldPriceToman,
        bool IsInStock,
        string? WarrantyLabel,
        decimal Rating,
        int ReviewCount);
}
