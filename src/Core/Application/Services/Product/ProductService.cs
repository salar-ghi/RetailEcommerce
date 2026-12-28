using Domain.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace Application.Services;

public class ProductService : IProductService
{
    private const int MaxHomeSectionTake = 20;
    private const int MaxGlobalSearchLimit = 24;
    private const int GlobalSearchCategoryLimit = 5;
    private const int GlobalSearchBannerLimit = 3;
    private const string GlobalSearchVersionKey = "global-search:version";
    private static readonly TimeSpan GlobalSearchCacheTtl = TimeSpan.FromSeconds(30);

    private readonly IMapper _mapper;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IImageHelper _imageHelper;
    private readonly IHomeCacheService? _homeCacheService;
    private readonly IRedisCacheService? _cacheService;
    private readonly IMemoryCache? _memoryCache;
    private readonly IServiceScopeFactory? _scopeFactory;

    public ProductService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IImageHelper imageHelper,
        IHomeCacheService? homeCacheService = null,
        IRedisCacheService? cacheService = null,
        IMemoryCache? memoryCache = null,
        IServiceScopeFactory? scopeFactory = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _imageHelper = imageHelper;
        _homeCacheService = homeCacheService;
        _cacheService = cacheService;
        _memoryCache = memoryCache;
        _scopeFactory = scopeFactory;
    }

    public async Task<IEnumerable<ProductDto>> GetAllProductsAsync()
    {
        var products = await BuildProductSummaryQuery()
            .OrderByDescending(product => product.Id)
            .ToListAsync();

        return NormalizeProductsMediaPaths(_mapper.Map<IEnumerable<ProductDto>>(products));
    }

    public async Task<IReadOnlyList<ProductCardDto>> GetAllProductCardsAsync()
    {
        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted && product.IsActive)
            .AsNoTracking()
            .OrderByDescending(product => product.CreatedTime)
            .ThenByDescending(product => product.Id);

        return await ProductCardQueryHelper.ProjectToProductCardsAsync(
            query,
            _imageHelper,
            includeContentBlocks: true);
    }

    public async Task<IReadOnlyList<ProductCardDto>> GetAllProductCardsSlimAsync()
    {
        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted && product.IsActive)
            .AsNoTracking()
            .OrderByDescending(product => product.CreatedTime)
            .ThenByDescending(product => product.Id);

        return await ProductCardQueryHelper.ProjectToProductCardsAsync(
            query,
            _imageHelper,
            includeContentBlocks: false,
            includeIntroSummary: true);
    }

    public Task<ProductCatalogPagedResultDto> GetProductCardsPagedAsync(ProductCatalogQueryParams queryParams)
    {
        return GetProductCardsPagedInternalAsync(queryParams, forceLean: false, includeIntroSummary: false);
    }

    public Task<ProductCatalogPagedResultDto> GetProductCardsPagedSlimAsync(ProductCatalogQueryParams queryParams)
    {
        return GetProductCardsPagedInternalAsync(queryParams, forceLean: true, includeIntroSummary: true);
    }

    private async Task<ProductCatalogPagedResultDto> GetProductCardsPagedInternalAsync(
        ProductCatalogQueryParams queryParams,
        bool forceLean,
        bool includeIntroSummary)
    {
        queryParams ??= new ProductCatalogQueryParams();
        var (page, pageSize) = ProductCardQueryHelper.NormalizePagination(queryParams.EffectivePage, queryParams.PageSize);

        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted)
            .AsNoTracking();

        var statusFilter = queryParams.Status?.Trim().ToLowerInvariant();
        if (statusFilter == "inactive")
        {
            query = query.Where(product => !product.IsActive);
        }
        else if (statusFilter != "all")
        {
            query = query.Where(product => product.IsActive);
        }

        HashSet<int>? allowedCategoryIds = null;

        if (queryParams.CategoryId.HasValue || !string.IsNullOrWhiteSpace(queryParams.CategorySlug))
        {
            var allCategories = await LoadCategoryLookupAsync();

            if (queryParams.CategoryId.HasValue)
            {
                allowedCategoryIds = CategorySlugResolver.CollectDescendantIds(allCategories, queryParams.CategoryId.Value);
                if (allowedCategoryIds.Count == 0)
                {
                    allowedCategoryIds.Add(queryParams.CategoryId.Value);
                }
            }

            if (!string.IsNullOrWhiteSpace(queryParams.CategorySlug))
            {
                var (_, slugCategoryIds) = CategorySlugResolver.Resolve(allCategories, queryParams.CategorySlug);
                if (allowedCategoryIds == null)
                {
                    allowedCategoryIds = slugCategoryIds;
                }
                else
                {
                    allowedCategoryIds.IntersectWith(slugCategoryIds);
                }
            }

            if (allowedCategoryIds is { Count: 0 })
            {
                return new ProductCatalogPagedResultDto
                {
                    Items = Array.Empty<ProductCardDto>(),
                    TotalCount = 0,
                    Page = page,
                    PageSize = pageSize
                };
            }

            query = query.Where(product => allowedCategoryIds!.Contains(product.CategoryId));
        }

        if (!string.IsNullOrWhiteSpace(queryParams.Brands))
        {
            var brandIds = await ResolveBrandFilterIdsAsync(queryParams.Brands);
            if (brandIds.Count == 0)
            {
                return new ProductCatalogPagedResultDto
                {
                    Items = Array.Empty<ProductCardDto>(),
                    TotalCount = 0,
                    Page = page,
                    PageSize = pageSize
                };
            }

            query = query.Where(product => brandIds.Contains(product.BrandId));
        }

        query = ProductCardQueryHelper.ApplySearchFilter(query, queryParams.Search);
        query = ProductCardQueryHelper.ApplyInStockFilter(query, queryParams.InStock);
        query = ProductCardQueryHelper.ApplyPriceFilter(query, queryParams.MinPrice, queryParams.MaxPrice);

        var (lowStockCount, outOfStockCount) = await ProductCardQueryHelper.ComputeStockHealthCountsAsync(query);

        query = ProductCardQueryHelper.ApplyStockHealthFilter(query, queryParams.StockHealth);

        var totalCount = await query.CountAsync();
        var pagedQuery = ProductCardQueryHelper.ApplySort(query, queryParams.EffectiveSort)
            .Skip((page - 1) * pageSize)
            .Take(pageSize);

        var items = await ProductCardQueryHelper.ProjectToProductCardsAsync(
            pagedQuery,
            _imageHelper,
            includeContentBlocks: !forceLean && !queryParams.UseLeanProjection,
            includeIntroSummary: includeIntroSummary);

        return new ProductCatalogPagedResultDto
        {
            Items = items,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
            LowStockCount = lowStockCount,
            OutOfStockCount = outOfStockCount
        };
    }

    private async Task<HashSet<int>> ResolveBrandFilterIdsAsync(string brandsParam)
    {
        var tokens = brandsParam
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();

        var resolvedIds = new HashSet<int>();
        var slugTokens = new List<string>();

        foreach (var token in tokens)
        {
            if (int.TryParse(token, out var id) && id > 0)
            {
                resolvedIds.Add(id);
            }
            else
            {
                slugTokens.Add(token.Replace('-', ' ').Replace('_', ' ').Trim().ToLowerInvariant());
            }
        }

        if (slugTokens.Count > 0)
        {
            var brandLookup = await ReferenceCacheHelper.GetOrCreateAsync(
                "ref:brands:lookup",
                () => _unitOfWork.Brands.GetAll(b => !b.IsDeleted)
                    .AsNoTracking()
                    .Select(b => new BrandLookupItem(b.Id, b.Name))
                    .ToListAsync(),
                _memoryCache,
                _cacheService);

            var slugSet = slugTokens.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var brand in brandLookup)
            {
                if (string.IsNullOrWhiteSpace(brand.Name))
                    continue;

                var normalizedName = brand.Name.Replace('-', ' ').Replace('_', ' ').Trim().ToLowerInvariant();
                var slug = CategorySlugResolver.ToSlug(brand.Name);
                if (slugSet.Contains(normalizedName) || slugSet.Contains(slug.Replace('-', ' ')))
                {
                    resolvedIds.Add(brand.Id);
                }
            }
        }

        return resolvedIds;
    }

    private sealed record BrandLookupItem(int Id, string Name);

    public async Task<ProductDto> GetProductByIdAsync(int id)
    {
        var product = await _unitOfWork.Products.GetProductDetailsByIdAsync(id);

        if (product == null)
            throw new KeyNotFoundException($"Product with ID {id} not found.");

        var productDto = _mapper.Map<ProductDto>(product);
        await PopulateFallbackLocationNamesAsync(productDto);
        NormalizeProductMediaPaths(productDto);

        return productDto;
    }

    public async Task<ProductDto> GetProductAdminDetailByIdAsync(int id)
    {
        var product = await _unitOfWork.Products.GetProductDetailsByIdAsync(id);
        if (product == null)
            throw new KeyNotFoundException($"Product with ID {id} not found.");

        var productDto = _mapper.Map<ProductDto>(product);
        await PopulateFallbackLocationNamesAsync(productDto);
        NormalizeProductMediaPaths(productDto);
        return productDto;
    }

    private async Task PopulateFallbackLocationNamesAsync(ProductDto productDto)
    {
        var stock = productDto.Stock;
        if (stock == null)
            return;

        if (stock.SpaceId.HasValue && string.IsNullOrWhiteSpace(stock.SpaceName))
        {
            var space = await _unitOfWork.StorageSpaces.GetByIdAsync(stock.SpaceId.Value);
            if (space != null)
                stock.SpaceName = space.Name;
        }

        if (stock.ZoneId.HasValue && string.IsNullOrWhiteSpace(stock.ZoneName))
        {
            var zone = await _unitOfWork.StorageZones.GetByIdAsync(stock.ZoneId.Value);
            if (zone != null)
                stock.ZoneName = zone.Name;
        }

        if (stock.ShelfId.HasValue && string.IsNullOrWhiteSpace(stock.ShelfCode))
        {
            var shelf = await _unitOfWork.Shelves.GetByIdAsync(stock.ShelfId.Value);
            if (shelf != null)
                stock.ShelfCode = shelf.Code;
        }
    }

    public async Task<ProductDto> GetProductDetailByIdAsync(int id)
    {
        var cacheKey = ProductStockHelper.GetProductDetailCacheKey(id);

        if (_memoryCache != null && _memoryCache.TryGetValue<ProductDto>(cacheKey, out var memoryCached) && memoryCached != null)
        {
            return memoryCached;
        }

        if (_cacheService != null)
        {
            var redisCached = await _cacheService.GetCachedDataAsync<ProductDto>(cacheKey);
            if (redisCached != null)
            {
                _memoryCache?.Set(cacheKey, redisCached, ProductStockHelper.ProductDetailL1CacheTtl);
                return redisCached;
            }
        }

        var detail = await _unitOfWork.Products.GetStorefrontProductDetailByIdAsync(id);
        if (detail == null)
            throw new KeyNotFoundException($"Product with ID {id} not found.");

        var productDto = MapStorefrontDetailToDto(detail);
        NormalizeProductMediaPaths(productDto);

        _memoryCache?.Set(cacheKey, productDto, ProductStockHelper.ProductDetailL1CacheTtl);
        if (_cacheService != null)
        {
            await _cacheService.SetCachedDataAsync(cacheKey, productDto, ProductStockHelper.ProductDetailL2CacheTtl);
        }

        return productDto;
    }

    public async Task<IEnumerable<ProductDto>> GetProductsByCategory(string categoryName)
    {
        var categoryIds = await GetCategoryAndChildIdsByNameAsync(categoryName);
        if (!categoryIds.Any())
            return Enumerable.Empty<ProductDto>();

        var products = await BuildProductSummaryQuery()
            .Where(product => categoryIds.Contains(product.CategoryId))
            .OrderByDescending(product => product.Id)
            .Take(10)
            .ToListAsync();

        return NormalizeProductsMediaPaths(_mapper.Map<List<ProductDto>>(products));
    }

    public async Task<IEnumerable<ProductDto>> GetDiscountedProductsAsync(int take = 10)
    {
        var products = await BuildProductSummaryQuery()
            .Where(product => product.Batches.Any(batch => !batch.IsDeleted && batch.CostPrice > batch.SellingPrice && batch.SellingPrice > 0))
            .OrderByDescending(product => product.Batches
                .Where(batch => !batch.IsDeleted && batch.CostPrice > batch.SellingPrice && batch.SellingPrice > 0)
                .Max(batch => (batch.CostPrice - batch.SellingPrice) / batch.CostPrice))
            .Take(take)
            .ToListAsync();

        return NormalizeProductsMediaPaths(_mapper.Map<List<ProductDto>>(products));
    }

    public async Task<IReadOnlyList<HomeProductSummaryDto>> GetHomeCategoryProductsAsync(
        string categoryName,
        int take = 10,
        bool orderByNewest = false)
    {
        var clampedTake = Math.Clamp(take, 1, MaxHomeSectionTake);
        var categoryIds = await GetCategoryAndChildIdsByNameAsync(categoryName);
        if (categoryIds.Count == 0)
            return Array.Empty<HomeProductSummaryDto>();

        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted && product.IsActive)
            .AsNoTracking()
            .Where(product => categoryIds.Contains(product.CategoryId));

        query = orderByNewest
            ? query.OrderByDescending(product => product.CreatedTime).ThenByDescending(product => product.Id)
            : query.OrderByDescending(product => product.Id);

        var rows = await query
            .Take(clampedTake)
            .Select(product => new
            {
                Id = (int)product.Id,
                product.Name,
                product.Description,
                CategoryName = product.Category != null ? product.Category.Name : string.Empty,
                PrimaryImageUrl = product.Images
                    .Where(image => !image.IsDeleted && image.ImageUrl != null && !image.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(image => image.IsPrimary)
                    .Select(image => image.ImageUrl)
                    .FirstOrDefault(),
                product.PricingStrategy,
                product.WarrantyName,
                product.WarrantyDurationMonths,
                Prices = product.Batches
                    .Where(batch => !batch.IsDeleted)
                    .Select(batch => new HomeProductBatchPriceDto(
                        batch.Id,
                        batch.SellingPrice,
                        batch.CostPrice,
                        batch.EffectiveDate,
                        batch.Quantity,
                        batch.SoldQuantity,
                        batch.CreatedTime))
                    .ToList(),
                HasIntroduction = product.ContentBlocks.Any(block => !block.IsDeleted),
                IntroTexts = product.ContentBlocks
                    .Where(block => !block.IsDeleted && block.Text != null && block.Text != "")
                    .OrderBy(block => block.SortOrder)
                    .ThenBy(block => block.Id)
                    .Select(block => block.Text)
                    .Take(2)
                    .ToList()
            })
            .ToListAsync();

        return rows
            .Select(row => new HomeProductSummaryDto(
                Id: row.Id,
                Name: row.Name,
                CategoryName: row.CategoryName ?? string.Empty,
                PrimaryImageUrl: NormalizeStoredPath(row.PrimaryImageUrl),
                PricingStrategy: ProductPricingCalculator.NormalizeStrategy(row.PricingStrategy),
                Prices: row.Prices,
                IntroSummary: ProductContentBlockHelper.BuildIntroSummaryFromTexts(row.IntroTexts, row.Description),
                HasIntroduction: row.HasIntroduction,
                WarrantyName: row.WarrantyName,
                WarrantyDurationMonths: row.WarrantyDurationMonths,
                WarrantyLabel: ProductWarrantyHelper.BuildWarrantyLabel(row.WarrantyName, row.WarrantyDurationMonths)))
            .ToList();
    }

    public async Task<IReadOnlyList<HomeProductSummaryDto>> GetHomeDiscountedProductsAsync(int take = 10)
    {
        var clampedTake = Math.Clamp(take, 1, MaxHomeSectionTake);
        var candidateIds = await _unitOfWork.Products.GetTopDiscountedProductIdsAsync(clampedTake * 2);
        if (candidateIds.Count == 0)
            return Array.Empty<HomeProductSummaryDto>();

        var rows = await _unitOfWork.Products.GetAll(product =>
                !product.IsDeleted &&
                product.IsActive &&
                candidateIds.Contains(product.Id))
            .AsNoTracking()
            .Select(product => new
            {
                Id = (int)product.Id,
                product.Name,
                product.Description,
                CategoryName = product.Category != null ? product.Category.Name : string.Empty,
                PrimaryImageUrl = product.Images
                    .Where(image => !image.IsDeleted && image.ImageUrl != null && !image.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(image => image.IsPrimary)
                    .Select(image => image.ImageUrl)
                    .FirstOrDefault(),
                product.PricingStrategy,
                product.WarrantyName,
                product.WarrantyDurationMonths,
                Prices = product.Batches
                    .Where(batch => !batch.IsDeleted)
                    .Select(batch => new HomeProductBatchPriceDto(
                        batch.Id,
                        batch.SellingPrice,
                        batch.CostPrice,
                        batch.EffectiveDate,
                        batch.Quantity,
                        batch.SoldQuantity,
                        batch.CreatedTime))
                    .ToList(),
                HasIntroduction = product.ContentBlocks.Any(block => !block.IsDeleted),
                IntroTexts = product.ContentBlocks
                    .Where(block => !block.IsDeleted && block.Text != null && block.Text != "")
                    .OrderBy(block => block.SortOrder)
                    .ThenBy(block => block.Id)
                    .Select(block => block.Text)
                    .Take(2)
                    .ToList()
            })
            .ToListAsync();

        return rows
            .Select(row => new HomeProductSummaryDto(
                Id: row.Id,
                Name: row.Name,
                CategoryName: row.CategoryName ?? string.Empty,
                PrimaryImageUrl: NormalizeStoredPath(row.PrimaryImageUrl),
                PricingStrategy: ProductPricingCalculator.NormalizeStrategy(row.PricingStrategy),
                Prices: row.Prices,
                IntroSummary: ProductContentBlockHelper.BuildIntroSummaryFromTexts(row.IntroTexts, row.Description),
                HasIntroduction: row.HasIntroduction,
                WarrantyName: row.WarrantyName,
                WarrantyDurationMonths: row.WarrantyDurationMonths,
                WarrantyLabel: ProductWarrantyHelper.BuildWarrantyLabel(row.WarrantyName, row.WarrantyDurationMonths)))
            .Where(summary => ProductPricingCalculator.ResolveDiscount(summary.PricingStrategy, summary.Prices) is not null)
            .OrderByDescending(summary => ProductPricingCalculator.ResolveDiscount(summary.PricingStrategy, summary.Prices)!.Percentage)
            .Take(clampedTake)
            .ToList();
    }

    public Task<IReadOnlyList<ProductCardDto>> GetHomeCategoryProductCardsAsync(
        string categoryName,
        int take = 10,
        bool orderByNewest = false)
    {
        return GetHomeCategoryProductCardsInternalAsync(categoryName, take, orderByNewest, includeContentBlocks: true, includeIntroSummary: false);
    }

    public Task<IReadOnlyList<ProductCardDto>> GetHomeCategoryProductCardsSlimAsync(
        string categoryName,
        int take = 10,
        bool orderByNewest = false)
    {
        return GetHomeCategoryProductCardsInternalAsync(categoryName, take, orderByNewest, includeContentBlocks: false, includeIntroSummary: true);
    }

    private async Task<IReadOnlyList<ProductCardDto>> GetHomeCategoryProductCardsInternalAsync(
        string categoryName,
        int take,
        bool orderByNewest,
        bool includeContentBlocks,
        bool includeIntroSummary)
    {
        var clampedTake = Math.Clamp(take, 1, MaxHomeSectionTake);
        var categoryIds = await GetCategoryAndChildIdsByNameAsync(categoryName);
        if (categoryIds.Count == 0)
            return Array.Empty<ProductCardDto>();

        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted && product.IsActive)
            .AsNoTracking()
            .Where(product => categoryIds.Contains(product.CategoryId));

        query = orderByNewest
            ? query.OrderByDescending(product => product.CreatedTime).ThenByDescending(product => product.Id)
            : query.OrderByDescending(product => product.Id);

        var cards = await ProductCardQueryHelper.ProjectToProductCardsAsync(
            query.Take(clampedTake),
            _imageHelper,
            includeContentBlocks: includeContentBlocks,
            includeIntroSummary: includeIntroSummary);

        if (orderByNewest)
        {
            foreach (var card in cards)
            {
                card.IsNew = true;
            }
        }

        return cards;
    }

    public Task<IReadOnlyList<ProductCardDto>> GetHomeDiscountedProductCardsAsync(int take = 10)
    {
        return GetHomeDiscountedProductCardsInternalAsync(take, includeIntroSummary: false);
    }

    public Task<IReadOnlyList<ProductCardDto>> GetHomeDiscountedProductCardsSlimAsync(int take = 10)
    {
        return GetHomeDiscountedProductCardsInternalAsync(take, includeIntroSummary: true);
    }

    private async Task<IReadOnlyList<ProductCardDto>> GetHomeDiscountedProductCardsInternalAsync(int take, bool includeIntroSummary)
    {
        var clampedTake = Math.Clamp(take, 1, MaxHomeSectionTake);
        var candidateIds = await _unitOfWork.Products.GetTopDiscountedProductIdsAsync(clampedTake * 2);
        if (candidateIds.Count == 0)
        {
            return Array.Empty<ProductCardDto>();
        }

        var query = _unitOfWork.Products.GetAll(product =>
                !product.IsDeleted &&
                product.IsActive &&
                candidateIds.Contains(product.Id))
            .AsNoTracking();

        var cards = await ProductCardQueryHelper.ProjectToProductCardsAsync(
            query,
            _imageHelper,
            includeContentBlocks: false,
            includeIntroSummary: includeIntroSummary);

        return cards
            .Where(card => card.DiscountPrice.HasValue && card.DiscountPercentage is > 0)
            .OrderByDescending(card => card.DiscountPercentage)
            .ThenByDescending(card => card.Id)
            .Take(clampedTake)
            .ToList();
    }

    public async Task<IReadOnlyList<ProductCardDto>> GetHomeNewestProductCardsSlimAsync(int take = 10)
    {
        var clampedTake = Math.Clamp(take, 1, MaxHomeSectionTake);

        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted && product.IsActive)
            .AsNoTracking()
            .OrderByDescending(product => product.CreatedTime)
            .ThenByDescending(product => product.Id)
            .Take(clampedTake);

        return await ProductCardQueryHelper.ProjectToProductCardsAsync(
            query,
            _imageHelper,
            includeContentBlocks: false,
            includeIntroSummary: true);
    }

    public async Task<ProductDto> AddProductAsync(CreateProductRequest dto)
    {
        var product = new Product();
        var resolvedLocation = await ResolveStockLocationAsync(dto.Stock);

        ApplyProductScalars(product, dto, resolvedLocation);
        ApplyDimensions(product, dto.Dimensions);
        ReplaceTags(product, dto.Tags);
        ReplaceSupplier(product, dto.SupplierId);
        ReplaceBatchesAndStock(product, dto.Prices, dto.Stock, resolvedLocation);
        ReplaceAttributes(product, dto.Attributes);
        ReplaceAttributeValues(product, dto.AttributeValues);
        ReplaceVariants(product, dto.Variants);

        await Task.WhenAll(
            ReplaceImagesAsync(product, dto.Images, dto.CoverImage),
            ReplaceContentBlocksAsync(product, dto.ContentBlocks));

        var activeStockSum = product.Stocks.Where(s => !s.IsDeleted).Sum(s => s.Quantity);
        var effectiveQuantity = activeStockSum > 0
            ? activeStockSum
            : (dto.Stock?.Quantity ?? 0);
        await ApplyStorageUsageAsync(effectiveQuantity, resolvedLocation);
        await _unitOfWork.Products.AddAsync(product);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(product.Id, _homeCacheService, _cacheService, _memoryCache);
        await ReferenceCacheHelper.InvalidateCategoryProductCountsAsync(_memoryCache, _cacheService);
        _memoryCache?.Remove(GlobalSearchVersionKey);

        var productDto = _mapper.Map<ProductDto>(product);
        NormalizeProductMediaPaths(productDto);
        return productDto;
    }

    public async Task<ProductDto> UpdateProductAsync(int id, UpdateProductRequest dto)
    {
        var product = await _unitOfWork.Products.GetProductForUpdateByIdAsync(id);

        if (product == null)
            throw new KeyNotFoundException($"Product with ID {id} not found.");

        var oldStockQuantity = product.Stocks.Where(s => !s.IsDeleted).Sum(s => s.Quantity);
        var resolvedLocation = await ResolveStockLocationAsync(dto.Stock);

        ApplyProductScalars(product, dto, resolvedLocation);
        ApplyDimensions(product, dto.Dimensions);
        ReplaceTags(product, dto.Tags);
        ReplaceSupplier(product, dto.SupplierId);
        if (dto.Prices != null)
        {
            ReplaceBatchesAndStock(product, dto.Prices, dto.Stock, resolvedLocation);
        }
        else if (dto.Stock != null)
        {
            ReplaceStock(product, dto.Stock, resolvedLocation);
        }

        if (!product.HasExpirationDate)
        {
            foreach (var existingBatch in product.Batches)
            {
                existingBatch.ExpiryDate = null;
            }
        }
        ReplaceAttributes(product, dto.Attributes);
        ReplaceAttributeValues(product, dto.AttributeValues);
        ReplaceVariants(product, dto.Variants);

        await Task.WhenAll(
            ReplaceImagesAsync(product, dto.Images, dto.CoverImage),
            ReplaceContentBlocksAsync(product, dto.ContentBlocks));

        var activeStockSum = product.Stocks.Where(s => !s.IsDeleted).Sum(s => s.Quantity);
        var newStockQuantity = activeStockSum > 0
            ? activeStockSum
            : (dto.Stock?.Quantity ?? 0);
        await ApplyStorageUsageAsync(newStockQuantity - oldStockQuantity, resolvedLocation);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(product.Id, _homeCacheService, _cacheService, _memoryCache);
        await ReferenceCacheHelper.InvalidateCategoryProductCountsAsync(_memoryCache, _cacheService);
        _memoryCache?.Remove(GlobalSearchVersionKey);

        var refreshed = await _unitOfWork.Products.GetProductDetailsByIdAsync(id) ?? product;
        var productDto = _mapper.Map<ProductDto>(refreshed);
        await PopulateFallbackLocationNamesAsync(productDto);
        NormalizeProductMediaPaths(productDto);
        return productDto;
    }

    public async Task DeleteProductAsync(int id)
    {
        var product = await _unitOfWork.Products.GetByIdAsync(id);
        if (product != null)
        {
            await _unitOfWork.Products.DeleteAsync(product);
            await _unitOfWork.SaveChangesAsync();
            await ProductStockHelper.InvalidateProductCachesAsync(product.Id, _homeCacheService, _cacheService, _memoryCache);
            await ReferenceCacheHelper.InvalidateCategoryProductCountsAsync(_memoryCache, _cacheService);
        }
    }

    public async Task<IEnumerable<ProductDto>> SearchProductsAsync(string searchTerm)
    {
        var products = await _unitOfWork.Products.SearchProductsAsync(searchTerm);
        return NormalizeProductsMediaPaths(_mapper.Map<IEnumerable<ProductDto>>(products));
    }

    public async Task<GlobalSearchResponseDto> GlobalSearchAsync(
        string? query,
        int limit = 8,
        CancellationToken cancellationToken = default)
    {
        var clampedLimit = Math.Clamp(limit, 1, MaxGlobalSearchLimit);
        var trimmed = query?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return new GlobalSearchResponseDto
            {
                Query = string.Empty
            };
        }

        var normalizedDigits = TextNormalizationHelper.NormalizeDigits(trimmed);
        var normalizedAlt = TextNormalizationHelper.NormalizePersianLetters(normalizedDigits);
        var normalizedCacheTerm = string.Join(
                ' ',
                normalizedAlt.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToLowerInvariant();

        var cacheKey = BuildGlobalSearchCacheKey(clampedLimit, normalizedCacheTerm);
        if (_memoryCache != null &&
            cacheKey != null &&
            _memoryCache.TryGetValue<GlobalSearchResponseDto>(cacheKey, out var cached) &&
            cached is not null)
        {
            return cached;
        }

        var (products, totalProducts, categories, banners) = await ExecuteGlobalSearchQueriesAsync(
            trimmed,
            normalizedAlt,
            clampedLimit,
            cancellationToken);

        var response = new GlobalSearchResponseDto
        {
            Query = trimmed,
            Products = products,
            Categories = categories,
            Banners = banners,
            TotalProducts = totalProducts
        };

        if (_memoryCache != null && cacheKey != null)
        {
            _memoryCache.Set(cacheKey, response, GlobalSearchCacheTtl);
        }

        return response;
    }

    private string? BuildGlobalSearchCacheKey(int limit, string normalizedQuery)
    {
        if (_memoryCache == null)
        {
            return null;
        }

        var version = _memoryCache.GetOrCreate(GlobalSearchVersionKey, static entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            return Guid.NewGuid().ToString("N")[..8];
        });

        return $"global-search:{version}:{limit}:{normalizedQuery}";
    }

    private async Task<(
        IReadOnlyList<ProductCardDto> Products,
        int TotalProducts,
        IReadOnlyList<GlobalSearchCategoryDto> Categories,
        IReadOnlyList<GlobalSearchBannerDto> Banners)> ExecuteGlobalSearchQueriesAsync(
        string term,
        string altTerm,
        int limit,
        CancellationToken cancellationToken)
    {
        var canRunParallel = CanRunParallelScopes();
        if (canRunParallel && _scopeFactory != null)
        {
            var productsTask = RunInScopeAsync(
                sp => SearchProductsForGlobalAsync(
                    sp.GetRequiredService<IUnitOfWork>(),
                    term,
                    altTerm,
                    limit,
                    cancellationToken));
            var categoriesTask = RunInScopeAsync(
                sp => SearchCategoriesForGlobalAsync(
                    sp.GetRequiredService<IUnitOfWork>(),
                    term,
                    altTerm,
                    cancellationToken));
            var bannersTask = RunInScopeAsync(
                sp => SearchBannersForGlobalAsync(
                    sp.GetRequiredService<IUnitOfWork>(),
                    term,
                    altTerm,
                    cancellationToken));

            await Task.WhenAll(productsTask, categoriesTask, bannersTask);
            var (prods, total) = await productsTask;
            return (prods, total, await categoriesTask, await bannersTask);
        }

        var (products, totalProducts) = await SearchProductsForGlobalAsync(_unitOfWork, term, altTerm, limit, cancellationToken);
        var categories = await SearchCategoriesForGlobalAsync(_unitOfWork, term, altTerm, cancellationToken);
        var banners = await SearchBannersForGlobalAsync(_unitOfWork, term, altTerm, cancellationToken);
        return (products, totalProducts, categories, banners);
    }

    private bool CanRunParallelScopes()
    {
        return _scopeFactory != null && _unitOfWork.SupportsConcurrentScopes;
    }

    private async Task<T> RunInScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = _scopeFactory!.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private async Task<(IReadOnlyList<ProductCardDto> Products, int TotalProducts)> SearchProductsForGlobalAsync(
        IUnitOfWork uow,
        string term,
        string altTerm,
        int limit,
        CancellationToken cancellationToken)
    {
        var baseQuery = uow.Products.GetAll(p => !p.IsDeleted && p.IsActive).AsNoTracking();
        var isInMemory = ProductCardQueryHelper.IsInMemoryQueryProvider(baseQuery);

        IQueryable<Product> filteredQuery;
        if (isInMemory)
        {
            filteredQuery = baseQuery.Where(p =>
                MatchesInMemoryProduct(p, term) ||
                (!string.Equals(altTerm, term, StringComparison.Ordinal) && MatchesInMemoryProduct(p, altTerm)));
        }
        else if (!string.Equals(altTerm, term, StringComparison.Ordinal))
        {
            filteredQuery = baseQuery.Where(p =>
                (p.Name != null && (p.Name.Contains(term) || p.Name.Contains(altTerm))) ||
                (p.Brand != null && !p.Brand.IsDeleted && p.Brand.Name != null && (p.Brand.Name.Contains(term) || p.Brand.Name.Contains(altTerm))) ||
                (p.Category != null && !p.Category.IsDeleted && p.Category.Name != null && (p.Category.Name.Contains(term) || p.Category.Name.Contains(altTerm))) ||
                (p.WarrantyName != null && (p.WarrantyName.Contains(term) || p.WarrantyName.Contains(altTerm))) ||
                p.Tags.Any(pt => !pt.IsDeleted && pt.Tag != null && !pt.Tag.IsDeleted && pt.Tag.Name != null && (pt.Tag.Name.Contains(term) || pt.Tag.Name.Contains(altTerm))) ||
                p.AttributeValues.Any(av => !av.IsDeleted && (
                    (av.StringValue != null && (av.StringValue.Contains(term) || av.StringValue.Contains(altTerm))) ||
                    (av.AttributeOption != null && !av.AttributeOption.IsDeleted && (
                        (av.AttributeOption.Label != null && (av.AttributeOption.Label.Contains(term) || av.AttributeOption.Label.Contains(altTerm))) ||
                        (av.AttributeOption.Value != null && (av.AttributeOption.Value.Contains(term) || av.AttributeOption.Value.Contains(altTerm))))))));
        }
        else
        {
            filteredQuery = baseQuery.Where(p =>
                (p.Name != null && p.Name.Contains(term)) ||
                (p.Brand != null && !p.Brand.IsDeleted && p.Brand.Name != null && p.Brand.Name.Contains(term)) ||
                (p.Category != null && !p.Category.IsDeleted && p.Category.Name != null && p.Category.Name.Contains(term)) ||
                (p.WarrantyName != null && p.WarrantyName.Contains(term)) ||
                p.Tags.Any(pt => !pt.IsDeleted && pt.Tag != null && !pt.Tag.IsDeleted && pt.Tag.Name != null && pt.Tag.Name.Contains(term)) ||
                p.AttributeValues.Any(av => !av.IsDeleted && (
                    (av.StringValue != null && av.StringValue.Contains(term)) ||
                    (av.AttributeOption != null && !av.AttributeOption.IsDeleted && (
                        (av.AttributeOption.Label != null && av.AttributeOption.Label.Contains(term)) ||
                        (av.AttributeOption.Value != null && av.AttributeOption.Value.Contains(term)))))));
        }

        var totalProducts = await filteredQuery.CountAsync(cancellationToken);
        if (totalProducts == 0)
        {
            return (Array.Empty<ProductCardDto>(), 0);
        }

        var orderedQuery = isInMemory
            ? filteredQuery
                .OrderByDescending(p => p.Name != null && p.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(p => p.CreatedTime)
                .ThenByDescending(p => p.Id)
            : filteredQuery
                .OrderByDescending(p => p.Name != null && p.Name.StartsWith(term) ? 1 : 0)
                .ThenByDescending(p => p.CreatedTime)
                .ThenByDescending(p => p.Id);

        var cards = await ProductCardQueryHelper.ProjectToProductCardsAsync(
            orderedQuery.Take(limit),
            _imageHelper,
            includeContentBlocks: false,
            includeIntroSummary: false);

        foreach (var card in cards)
        {
            card.ContentBlocks = null;
            card.ThumbnailUrl ??= card.CoverImage;
        }

        return (cards, totalProducts);
    }

    private static bool MatchesInMemoryProduct(Product p, string term) =>
        (p.Name != null && p.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
        (p.Brand != null && !p.Brand.IsDeleted && p.Brand.Name != null && p.Brand.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
        (p.Category != null && !p.Category.IsDeleted && p.Category.Name != null && p.Category.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
        (p.WarrantyName != null && p.WarrantyName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
        (p.Tags != null && p.Tags.Any(pt => !pt.IsDeleted && pt.Tag != null && !pt.Tag.IsDeleted && pt.Tag.Name != null && pt.Tag.Name.Contains(term, StringComparison.OrdinalIgnoreCase))) ||
        (p.AttributeValues != null && p.AttributeValues.Any(av => !av.IsDeleted && (
            (av.StringValue != null && av.StringValue.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
            (av.AttributeOption != null && !av.AttributeOption.IsDeleted && (
                (av.AttributeOption.Label != null && av.AttributeOption.Label.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                (av.AttributeOption.Value != null && av.AttributeOption.Value.Contains(term, StringComparison.OrdinalIgnoreCase)))))));

    private async Task<IReadOnlyList<GlobalSearchCategoryDto>> SearchCategoriesForGlobalAsync(
        IUnitOfWork uow,
        string term,
        string altTerm,
        CancellationToken cancellationToken)
    {
        var allCategories = await uow.Categories.GetAll(c => !c.IsDeleted)
            .AsNoTracking()
            .Select(c => new CategoryLookupItem(
                c.Id,
                c.Name,
                c.Description,
                c.ParentId,
                c.ImageUrl,
                c.CreatedTime))
            .ToListAsync(cancellationToken);

        if (allCategories.Count == 0)
        {
            return Array.Empty<GlobalSearchCategoryDto>();
        }

        var termSlug = CategorySlugResolver.ToSlug(altTerm);
        var (resolvedMatch, _) = CategorySlugResolver.Resolve(allCategories, altTerm);

        var matches = new List<(int Score, GlobalSearchCategoryDto Dto)>();
        foreach (var cat in allCategories)
        {
            if (string.IsNullOrWhiteSpace(cat.Name))
            {
                continue;
            }

            var slug = CategorySlugResolver.ToSlug(cat.Name);
            var normalizedCatName = TextNormalizationHelper.NormalizePersianLetters(cat.Name);

            var exactName = string.Equals(cat.Name.Trim(), term, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(normalizedCatName, altTerm, StringComparison.OrdinalIgnoreCase);
            var prefixName = cat.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase) ||
                             normalizedCatName.StartsWith(altTerm, StringComparison.OrdinalIgnoreCase);
            var containsName = cat.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                               normalizedCatName.Contains(altTerm, StringComparison.OrdinalIgnoreCase);
            var containsSlug = !string.IsNullOrEmpty(slug) &&
                               (slug.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                (!string.IsNullOrEmpty(termSlug) && slug.Contains(termSlug, StringComparison.OrdinalIgnoreCase)));
            var isResolvedMatch = resolvedMatch != null && resolvedMatch.Id == cat.Id;

            if (!containsName && !containsSlug && !isResolvedMatch)
            {
                continue;
            }

            var score = exactName ? 4 : prefixName ? 3 : (containsName || containsSlug) ? 2 : 1;
            var normalizedImage = ProductCardQueryHelper.NormalizeStoredPath(cat.ImageUrl, _imageHelper);
            var thumb = string.IsNullOrWhiteSpace(normalizedImage)
                ? null
                : _imageHelper.GetThumbnailUrl(normalizedImage) ?? normalizedImage;

            matches.Add((score, new GlobalSearchCategoryDto
            {
                Id = cat.Id,
                Name = cat.Name,
                Slug = slug,
                Image = normalizedImage,
                ThumbnailUrl = thumb,
                ParentId = cat.ParentId
            }));
        }

        return matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Dto.Id)
            .Take(GlobalSearchCategoryLimit)
            .Select(m => m.Dto)
            .ToList();
    }

    private async Task<IReadOnlyList<GlobalSearchBannerDto>> SearchBannersForGlobalAsync(
        IUnitOfWork uow,
        string term,
        string altTerm,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var baseQuery = uow.Banners.GetAll(b =>
                !b.IsDeleted &&
                b.IsActive &&
                (b.StartDate == null || b.StartDate <= now) &&
                (b.EndDate == null || b.EndDate >= now))
            .AsNoTracking();

        var isInMemory = ProductCardQueryHelper.IsInMemoryQueryProvider(baseQuery);
        IQueryable<Banner> filteredQuery;

        if (isInMemory)
        {
            filteredQuery = baseQuery.Where(b =>
                MatchesInMemoryBanner(b, term) ||
                (!string.Equals(altTerm, term, StringComparison.Ordinal) && MatchesInMemoryBanner(b, altTerm)));
        }
        else if (!string.Equals(altTerm, term, StringComparison.Ordinal))
        {
            filteredQuery = baseQuery.Where(b =>
                (b.Name != null && (b.Name.Contains(term) || b.Name.Contains(altTerm))) ||
                (b.Description != null && (b.Description.Contains(term) || b.Description.Contains(altTerm))) ||
                (b.Link != null && (b.Link.Contains(term) || b.Link.Contains(altTerm))));
        }
        else
        {
            filteredQuery = baseQuery.Where(b =>
                (b.Name != null && b.Name.Contains(term)) ||
                (b.Description != null && b.Description.Contains(term)) ||
                (b.Link != null && b.Link.Contains(term)));
        }

        var rows = await filteredQuery
            .OrderByDescending(b => b.Priority)
            .ThenByDescending(b => b.CreatedTime)
            .ThenByDescending(b => b.Id)
            .Take(GlobalSearchBannerLimit)
            .Select(b => new
            {
                b.Id,
                b.Name,
                b.Description,
                b.Link,
                b.ImageUrl,
                b.MobileImageUrl
            })
            .ToListAsync(cancellationToken);

        return rows.Select(b => new GlobalSearchBannerDto
        {
            Id = b.Id,
            Title = b.Name ?? string.Empty,
            Description = b.Description,
            Link = string.IsNullOrWhiteSpace(b.Link) ? "/" : b.Link,
            ImageUrl = ProductCardQueryHelper.NormalizeStoredPath(b.ImageUrl, _imageHelper),
            MobileImageUrl = ProductCardQueryHelper.NormalizeStoredPath(b.MobileImageUrl, _imageHelper)
        }).ToList();
    }

    private static bool MatchesInMemoryBanner(Banner b, string term) =>
        (b.Name != null && b.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
        (b.Description != null && b.Description.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
        (b.Link != null && b.Link.Contains(term, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<ProductCardDto>> SearchProductsByNameAsync(string name, int page = 1, int pageSize = 24)
    {
        var (normalizedPage, normalizedPageSize) = ProductCardQueryHelper.NormalizePagination(page, pageSize);

        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted && product.IsActive)
            .AsNoTracking();

        if (!string.IsNullOrWhiteSpace(name))
        {
            var term = name.Trim().ToLower();
            query = query.Where(product => product.Name != null && product.Name.ToLower().Contains(term));
        }

        query = query
            .OrderByDescending(product => product.CreatedTime)
            .ThenByDescending(product => product.Id)
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize);

        return await ProductCardQueryHelper.ProjectToProductCardsAsync(
            query,
            _imageHelper,
            includeContentBlocks: true);
    }

    public async Task<IReadOnlyList<ProductCardDto>> SearchProductsByPriceRangeAsync(decimal minPrice, decimal maxPrice, int page = 1, int pageSize = 24)
    {
        var (normalizedPage, normalizedPageSize) = ProductCardQueryHelper.NormalizePagination(page, pageSize);

        // SQL pre-filter: any strategy-resolved price (fifo, latest, lifo, average, highest, lowest)
        // lies between a product's minimum and maximum batch selling prices.
        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted && product.IsActive)
            .AsNoTracking()
            .Where(product =>
                product.Batches.Any(b => !b.IsDeleted && b.SellingPrice >= minPrice) &&
                product.Batches.Any(b => !b.IsDeleted && b.SellingPrice <= maxPrice))
            .OrderByDescending(product => product.CreatedTime)
            .ThenByDescending(product => product.Id);

        var candidateCards = await ProductCardQueryHelper.ProjectToProductCardsAsync(query, _imageHelper);

        return candidateCards
            .Where(card =>
            {
                var effectivePrice = card.DiscountPrice ?? card.Price;
                return effectivePrice >= minPrice && effectivePrice <= maxPrice;
            })
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize)
            .ToList();
    }

    public async Task<IReadOnlyList<ProductCardDto>> SearchProductsByCategoryAsync(int categoryId, int page = 1, int pageSize = 24)
    {
        var (normalizedPage, normalizedPageSize) = ProductCardQueryHelper.NormalizePagination(page, pageSize);
        var allCategories = await LoadCategoryLookupAsync();
        var categoryIds = CategorySlugResolver.CollectDescendantIds(allCategories, categoryId);
        if (categoryIds.Count == 0)
        {
            categoryIds.Add(categoryId);
        }

        var query = _unitOfWork.Products.GetAll(product => !product.IsDeleted && product.IsActive)
            .AsNoTracking()
            .Where(product => categoryIds.Contains(product.CategoryId))
            .OrderByDescending(product => product.CreatedTime)
            .ThenByDescending(product => product.Id)
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize);

        return await ProductCardQueryHelper.ProjectToProductCardsAsync(
            query,
            _imageHelper,
            includeContentBlocks: true);
    }

    public async Task<IEnumerable<ProductAttributeValueDto>> GetProductAttributeValuesAsync(long productId)
    {
        var values = await _unitOfWork.Products.GetAttributeValuesByProductIdAsync(productId);
        return _mapper.Map<IEnumerable<ProductAttributeValueDto>>(values);
    }

    public async Task SaveProductAttributeValuesAsync(long productId, List<ProductAttributeValueDto> values)
    {
        var product = await _unitOfWork.Products.GetProductWithAttributeValuesAsync(productId);
        if (product == null)
            throw new KeyNotFoundException($"Product with ID {productId} not found.");

        ReplaceAttributeValues(product, values);
        await _unitOfWork.Products.UpdateAsync(product);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(productId, _homeCacheService, _cacheService, _memoryCache);
    }

    public async Task<IReadOnlyList<ProductContentBlockDto>> GetProductContentBlocksAsync(long productId)
    {
        var product = await _unitOfWork.Products.GetAll(p => p.Id == productId && !p.IsDeleted)
            .Include(p => p.ContentBlocks)
            .FirstOrDefaultAsync();

        if (product == null)
            throw new KeyNotFoundException($"Product with ID {productId} not found.");

        var blocks = _mapper.Map<List<ProductContentBlockDto>>(
            product.ContentBlocks
                .Where(b => !b.IsDeleted)
                .OrderBy(b => b.SortOrder)
                .ThenBy(b => b.Id));

        foreach (var block in blocks)
        {
            if (!string.IsNullOrWhiteSpace(block.Image))
            {
                block.Image = NormalizeStoredPath(block.Image) ?? string.Empty;
            }
        }

        return blocks;
    }

    public async Task<IReadOnlyList<ProductContentBlockDto>> SaveProductContentBlocksAsync(
        long productId,
        List<ProductContentBlockDto> contentBlocks)
    {
        var product = await _unitOfWork.Products.GetProductForUpdateByIdAsync(productId);
        if (product == null)
            throw new KeyNotFoundException($"Product with ID {productId} not found.");

        await ReplaceContentBlocksAsync(product, contentBlocks);
        product.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(productId, _homeCacheService, _cacheService, _memoryCache);

        var saved = _mapper.Map<List<ProductContentBlockDto>>(
            product.ContentBlocks
                .Where(b => !b.IsDeleted)
                .OrderBy(b => b.SortOrder)
                .ThenBy(b => b.Id));

        foreach (var block in saved)
        {
            if (!string.IsNullOrWhiteSpace(block.Image))
            {
                block.Image = NormalizeStoredPath(block.Image) ?? string.Empty;
            }
        }

        return saved;
    }

    public async Task<ProductDto> UpdatePricingStrategyAsync(long productId, string pricingStrategy)
    {
        var product = await _unitOfWork.Products.GetProductForUpdateByIdAsync(productId);
        if (product == null)
            throw new KeyNotFoundException($"Product with ID {productId} not found.");

        product.PricingStrategy = ProductPricingCalculator.NormalizeStrategy(pricingStrategy);
        product.ModifiedTime = DateTime.UtcNow;
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(productId, _homeCacheService, _cacheService, _memoryCache);

        var refreshed = await _unitOfWork.Products.GetProductDetailsByIdAsync(productId) ?? product;
        var dto = _mapper.Map<ProductDto>(refreshed);
        NormalizeProductMediaPaths(dto);
        return dto;
    }

    private IQueryable<Product> BuildProductSummaryQuery() => _unitOfWork.Products.GetActiveProductsSummaryQuery();

    private Task<List<CategoryLookupItem>> LoadCategoryLookupAsync()
    {
        return ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.CategoriesLookup,
            () => _unitOfWork.Categories.GetAll(category => !category.IsDeleted)
                .AsNoTracking()
                .Select(category => new CategoryLookupItem(
                    category.Id,
                    category.Name,
                    category.Description,
                    category.ParentId,
                    category.ImageUrl,
                    category.CreatedTime))
                .ToListAsync(),
            _memoryCache,
            _cacheService);
    }

    private async Task<HashSet<int>> GetCategoryAndChildIdsByNameAsync(string categoryName)
    {
        if (string.IsNullOrWhiteSpace(categoryName))
            return new HashSet<int>();

        var categories = await LoadCategoryLookupAsync();
        var (_, categoryIds) = CategorySlugResolver.Resolve(categories, categoryName);
        return categoryIds;
    }



    private ProductDto MapStorefrontDetailToDto(StorefrontProductDetail detail)
    {
        var normalizedStrategy = ProductPricingCalculator.NormalizeStrategy(detail.PricingStrategy);
        var priceSnapshots = detail.PriceBatches
            .Select(b => new ProductBatchPriceSnapshot(
                b.Id,
                b.SellingPrice,
                0m,
                b.EffectiveDate,
                b.CreatedTime,
                b.Quantity,
                b.SoldQuantity,
                IsDeleted: false))
            .ToList();

        var resolvedPrice = Math.Round(
            ProductPricingCalculator.ResolveDisplayPrice(normalizedStrategy, priceSnapshots),
            2,
            MidpointRounding.AwayFromZero);

        var contentBlocks = detail.ContentBlocks
            .Select(block => new ProductContentBlockDto
            {
                Id = string.IsNullOrWhiteSpace(block.ClientId) ? block.Id.ToString() : block.ClientId,
                Type = block.Type,
                Text = block.Text,
                Image = block.ImageUrl,
                Caption = block.Caption,
                SortOrder = block.SortOrder
            })
            .ToList();

        var introSummary = ProductContentBlockHelper.BuildIntroSummaryFromTexts(
            contentBlocks.Select(block => block.Text),
            detail.Description);

        return new ProductDto
        {
            Id = (int)detail.Id,
            Name = detail.Name,
            Description = detail.Description ?? string.Empty,
            Status = detail.Status?.ToString().ToLowerInvariant() ?? string.Empty,
            Availability = detail.Availability.ToString().ToLowerInvariant(),
            LegacyStatus = detail.Availability == ProductAvailability.Discontinued ? "discontinued" : detail.IsActive ? "active" : null,
            CategoryId = detail.CategoryId,
            CategoryName = detail.CategoryName,
            CategorySlug = CategorySlugResolver.ToSlug(detail.CategoryName),
            BrandId = detail.BrandId,
            BrandName = detail.BrandName,
            BrandLogo = detail.BrandLogo,
            Price = resolvedPrice,
            StockQuantity = detail.StockQuantity,
            IsInStock = ProductStockHelper.ComputeIsInStock(detail.Availability, detail.StockQuantity, detail.HasStockTrackedBatches),
            Rating = Math.Round(detail.Rating, 2, MidpointRounding.AwayFromZero),
            ReviewCount = detail.ReviewCount,
            Images = detail.Images.ToList(),
            ImageThumbnails = detail.GalleryImages
                .Select(img => new ProductGalleryImageDto
                {
                    Url = img.ImageUrl,
                    AltText = string.IsNullOrWhiteSpace(img.Description) ? detail.Name : img.Description,
                    IsPrimary = img.IsPrimary
                })
                .ToList(),
            CoverImage = detail.Images.FirstOrDefault() ?? string.Empty,
            Dimensions = detail.Dimensions == null
                ? null!
                : new DimensionDto
                {
                    Length = detail.Dimensions.Length,
                    Width = detail.Dimensions.Width,
                    Height = detail.Dimensions.Height,
                    Weight = detail.Dimensions.Weight,
                    DimensionUnit = detail.Dimensions.DimensionUnit ?? string.Empty,
                    WeightUnit = detail.Dimensions.WeightUnit ?? string.Empty
                },
            Prices = new List<BatchDto>(),
            Attributes = BuildDisplayAttributes(detail.AttributeValues),
            AttributeValues = new List<ProductAttributeValueDto>(),
            Variants = detail.VariantDefinitions
                .Select(variant => new VariantDto
                {
                    Name = variant.Name,
                    Type = variant.Type,
                    Required = variant.Required,
                    DisplayOrder = variant.DisplayOrder,
                    Options = variant.Options
                        .Select(option => new VariantOptionDto
                        {
                            Name = option.DisplayValue,
                            Value = option.ActualValue,
                            PriceAdjustment = option.PriceAdjustment,
                            StockQuantity = option.StockQuantity,
                            Sku = option.Sku,
                            IsAvailable = option.IsAvailable
                        })
                        .ToList()
                })
                .ToList(),
            Tags = detail.Tags.ToList(),
            PricingStrategy = normalizedStrategy,
            WarrantyName = detail.WarrantyName,
            WarrantyDurationMonths = detail.WarrantyDurationMonths,
            WarrantyLabel = ProductWarrantyHelper.BuildWarrantyLabel(detail.WarrantyName, detail.WarrantyDurationMonths),
            HasExpirationDate = detail.HasExpirationDate,
            SalesUnit = string.IsNullOrWhiteSpace(detail.SalesUnitMode)
                ? null
                : new SalesUnitConfigDto
                {
                    Mode = detail.SalesUnitMode,
                    WeightUnit = detail.SalesUnitWeightUnit,
                    PricePerWeightUnit = detail.SalesUnitPricePerWeightUnit,
                    PackWeight = detail.SalesUnitPackWeight,
                    PackLabel = detail.SalesUnitPackLabel
                },
            IntroSummary = introSummary,
            ContentBlocks = contentBlocks
        };
    }

    private static List<AttributeDto> BuildDisplayAttributes(IEnumerable<StorefrontProductAttributeValue>? attributeValues)
    {
        return (attributeValues ?? Enumerable.Empty<StorefrontProductAttributeValue>())
            .Select(value => new AttributeDto
            {
                Key = string.IsNullOrWhiteSpace(value.Code)
                    ? value.AttributeDefinitionId.ToString()
                    : value.Code,
                Name = value.Name,
                Value = value.DataType switch
                {
                    AttributeDataType.Integer => value.IntValue?.ToString(),
                    AttributeDataType.Decimal => value.DecimalValue?.ToString(),
                    AttributeDataType.Boolean => value.BoolValue?.ToString().ToLowerInvariant(),
                    AttributeDataType.Date => value.DateValue?.ToString("yyyy-MM-dd"),
                    AttributeDataType.Select => ResolveStorefrontSingleOptionValue(value),
                    AttributeDataType.MultiSelect => ResolveStorefrontMultipleOptionValues(value),
                    _ => value.StringValue
                }
            })
            .Where(attribute => !string.IsNullOrWhiteSpace(attribute.Value))
            .OrderBy(attribute => attribute.Name ?? attribute.Key)
            .ThenBy(attribute => attribute.Key)
            .ToList();
    }

    private static string? ResolveStorefrontSingleOptionValue(StorefrontProductAttributeValue value)
    {
        var label = value.SelectedOptionLabel ?? value.SelectedOptionValue;
        if (!string.IsNullOrWhiteSpace(label))
        {
            return label;
        }

        var option = value.DefinitionOptions.FirstOrDefault(o => o.Id == value.AttributeOptionId);
        return option?.Label ?? option?.Value ?? value.StringValue ?? value.AttributeOptionId?.ToString();
    }

    private static string? ResolveStorefrontMultipleOptionValues(StorefrontProductAttributeValue value)
    {
        var optionIds = DeserializeAttributeOptionIds(value.AttributeOptionIds);
        if (!optionIds.Any())
        {
            return value.StringValue;
        }

        var labels = value.DefinitionOptions
            .Where(option => optionIds.Contains(option.Id))
            .OrderBy(option => option.SortOrder)
            .ThenBy(option => option.Label ?? option.Value)
            .Select(option => option.Label ?? option.Value)
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .ToList();

        return labels.Any() ? string.Join(", ", labels) : string.Join(", ", optionIds);
    }

    private static List<AttributeDto> BuildDisplayAttributes(IEnumerable<ProductAttributeValue>? attributeValues)
    {
        return (attributeValues ?? Enumerable.Empty<ProductAttributeValue>())
            .Where(value => value.AttributeDefinition != null)
            .Select(value => new AttributeDto
            {
                Key = string.IsNullOrWhiteSpace(value.AttributeDefinition.Code)
                    ? value.AttributeDefinitionId.ToString()
                    : value.AttributeDefinition.Code,
                Name = value.AttributeDefinition.Name,
                Value = ResolveAttributeDisplayValue(value)
            })
            .Where(attribute => !string.IsNullOrWhiteSpace(attribute.Value))
            .OrderBy(attribute => attribute.Name ?? attribute.Key)
            .ThenBy(attribute => attribute.Key)
            .ToList();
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
            ?? value.AttributeDefinition.Options.FirstOrDefault(option => option.Id == value.AttributeOptionId);

        return option?.Label ?? option?.Value ?? value.StringValue ?? value.AttributeOptionId?.ToString();
    }

    private static string? ResolveMultipleOptionValues(ProductAttributeValue value)
    {
        var optionIds = DeserializeAttributeOptionIds(value.AttributeOptionIds);
        if (!optionIds.Any())
            return value.StringValue;

        var labels = value.AttributeDefinition.Options
            .Where(option => optionIds.Contains(option.Id))
            .OrderBy(option => option.SortOrder)
            .ThenBy(option => option.Label ?? option.Value)
            .Select(option => option.Label ?? option.Value)
            .Where(label => !string.IsNullOrWhiteSpace(label))
            .ToList();

        return labels.Any() ? string.Join(", ", labels) : string.Join(", ", optionIds);
    }

    private static int[] DeserializeAttributeOptionIds(string? optionIds)
    {
        if (string.IsNullOrWhiteSpace(optionIds))
            return Array.Empty<int>();

        try
        {
            return JsonSerializer.Deserialize<int[]>(optionIds) ?? Array.Empty<int>();
        }
        catch (JsonException)
        {
            return Array.Empty<int>();
        }
    }

    private List<ProductDto> NormalizeProductsMediaPaths(IEnumerable<ProductDto> products)
    {
        var productList = products.ToList();
        foreach (var product in productList)
        {
            NormalizeProductMediaPaths(product);
        }

        return productList;
    }

    private void NormalizeProductMediaPaths(ProductDto product)
    {
        if (product.Images != null)
        {
            product.Images = product.Images
                .Select(NormalizeStoredPath)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => path!)
                .ToList();
        }

        var normalizedCover = NormalizeStoredPath(product.CoverImage)
            ?? product.Images?.FirstOrDefault()
            ?? string.Empty;
        product.CoverImage = normalizedCover;
        product.ThumbnailUrl = string.IsNullOrWhiteSpace(normalizedCover)
            ? null
            : _imageHelper.GetThumbnailUrl(normalizedCover) ?? normalizedCover;

        if (product.ImageThumbnails != null && product.ImageThumbnails.Count > 0)
        {
            var normalizedGallery = new List<ProductGalleryImageDto>(product.ImageThumbnails.Count);
            foreach (var item in product.ImageThumbnails)
            {
                var url = NormalizeStoredPath(item.Url);
                if (string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }

                normalizedGallery.Add(new ProductGalleryImageDto
                {
                    Url = url,
                    ThumbnailUrl = _imageHelper.GetThumbnailUrl(url) ?? url,
                    AltText = string.IsNullOrWhiteSpace(item.AltText) ? product.Name : item.AltText,
                    IsPrimary = item.IsPrimary
                });
            }

            product.ImageThumbnails = normalizedGallery;
        }
        else
        {
            product.ImageThumbnails = (product.Images ?? new List<string>())
                .Select((url, index) => new ProductGalleryImageDto
                {
                    Url = url,
                    ThumbnailUrl = _imageHelper.GetThumbnailUrl(url) ?? url,
                    AltText = product.Name,
                    IsPrimary = !string.IsNullOrWhiteSpace(normalizedCover)
                        ? string.Equals(url, normalizedCover, StringComparison.OrdinalIgnoreCase)
                        : index == 0
                })
                .ToList();
        }

        product.BrandLogo = NormalizeStoredPath(product.BrandLogo);

        if (product.ContentBlocks != null)
        {
            foreach (var block in product.ContentBlocks)
            {
                if (!string.IsNullOrWhiteSpace(block.Image))
                {
                    block.Image = NormalizeStoredPath(block.Image) ?? string.Empty;
                }
            }
        }
    }

    private string? NormalizeStoredPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (value.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;

        var helperNormalized = _imageHelper.NormalizeMediaPath(value);
        if (!string.IsNullOrWhiteSpace(helperNormalized))
            return helperNormalized;

        return value.Trim().Replace('\\', '/').TrimStart('/');
    }

    private static void ApplyProductScalars(Product product, CreateProductRequest dto, (int? SpaceId, int? ZoneId, int? ShelfId, Shelf? Shelf) resolvedLocation)
    {
        product.Name = dto.Name;
        product.Description = dto.Description;
        product.CategoryId = dto.CategoryId;
        product.BrandId = dto.BrandId;
        product.IsActive = !string.Equals(dto.Status, "inactive", StringComparison.OrdinalIgnoreCase);
        product.HasExpirationDate = dto.HasExpirationDate;
        product.PricingStrategy = ProductPricingCalculator.NormalizeStrategy(dto.PricingStrategy ?? product.PricingStrategy);
        var warrantyName = string.IsNullOrWhiteSpace(dto.WarrantyName) ? null : dto.WarrantyName.Trim();
        if (warrantyName is { Length: > 200 })
            throw new ArgumentException("نام گارانتی نباید بیشتر از ۲۰۰ کاراکتر باشد.", nameof(dto.WarrantyName));
        if (dto.WarrantyDurationMonths is < 0)
            throw new ArgumentException("مدت گارانتی نمی‌تواند منفی باشد.", nameof(dto.WarrantyDurationMonths));
        product.WarrantyName = warrantyName;
        product.WarrantyDurationMonths = dto.WarrantyDurationMonths is > 0 ? dto.WarrantyDurationMonths : null;
        product.SalesUnitMode = dto.SalesUnit?.Mode;
        product.SalesUnitWeightUnit = dto.SalesUnit?.WeightUnit;
        product.SalesUnitPricePerWeightUnit = dto.SalesUnit?.PricePerWeightUnit;
        product.SalesUnitPackWeight = dto.SalesUnit?.PackWeight;
        product.SalesUnitPackLabel = dto.SalesUnit?.PackLabel;
        product.Status = Enum.TryParse<ProductStatus>(dto.Status, true, out var status) ? status : ProductStatus.Active;
        product.Availability = Enum.TryParse<ProductAvailability>(dto.Availability, true, out var availability) ? availability : ProductAvailability.Draft;
        product.StorageLocationNote = dto.Location ?? dto.Stock?.Location ?? product.StorageLocationNote ?? string.Empty;
        product.ReorderLevel = dto.ReorderLevel ?? dto.Stock?.ReorderThreshold;
        product.QuantityUnit = string.IsNullOrWhiteSpace(dto.Stock?.QuantityUnit)
            ? product.QuantityUnit
            : dto.Stock.QuantityUnit.Trim();
        product.SpaceId = resolvedLocation.SpaceId;
        product.ZoneId = resolvedLocation.ZoneId;
        product.ShelfId = resolvedLocation.ShelfId;
    }

    private static void ApplyDimensions(Product product, DimensionDto? dimensions)
    {
        if (dimensions == null)
        {
            product.Dimensions = null;
            return;
        }

        product.Dimensions ??= new ProductDimensions();
        product.Dimensions.Length = dimensions.Length;
        product.Dimensions.Width = dimensions.Width;
        product.Dimensions.Height = dimensions.Height;
        product.Dimensions.Weight = dimensions.Weight;
        product.Dimensions.DimensionUnit = dimensions.DimensionUnit;
        product.Dimensions.WeightUnit = dimensions.WeightUnit;
    }

    private async Task ReplaceImagesAsync(Product product, List<string>? images, string? coverImage)
    {
        product.Images.Clear();
        if (images == null)
            return;

        var validImages = images.Where(i => !string.IsNullOrWhiteSpace(i)).ToList();
        if (validImages.Count == 0)
            return;

        var normalizedCover = NormalizeStoredPath(coverImage);

        var tasks = validImages.Select(async image =>
        {
            var imageUrl = image.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? await _imageHelper.SaveBase64Image(image, "images/products", "product")
                : NormalizeStoredPath(image) ?? image.Trim().Replace('\\', '/').TrimStart('/');

            return new ProductImage
            {
                ImageUrl = imageUrl,
                IsPrimary = string.Equals(image, coverImage, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(imageUrl, coverImage, StringComparison.OrdinalIgnoreCase) ||
                            (!string.IsNullOrWhiteSpace(normalizedCover) &&
                             string.Equals(imageUrl, normalizedCover, StringComparison.OrdinalIgnoreCase))
            };
        });

        var productImages = await Task.WhenAll(tasks);
        foreach (var productImage in productImages)
        {
            product.Images.Add(productImage);
        }
    }

    private async Task ReplaceContentBlocksAsync(Product product, List<ProductContentBlockDto>? contentBlocks)
    {
        product.ContentBlocks.Clear();
        if (contentBlocks == null || contentBlocks.Count == 0)
            return;

        var normalizedTypes = new string[contentBlocks.Count];
        for (var i = 0; i < contentBlocks.Count; i++)
        {
            normalizedTypes[i] = ProductContentBlockHelper.NormalizeBlockType(contentBlocks[i].Type);
        }

        var tasks = contentBlocks.Select(async (block, index) =>
        {
            var type = normalizedTypes[index];
            var rawImage = !string.IsNullOrWhiteSpace(block.Image) ? block.Image : block.ImageUrl;

            var imageUrl = string.IsNullOrWhiteSpace(rawImage)
                ? null
                : rawImage.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                    ? await _imageHelper.SaveBase64Image(rawImage, "images/products/introduction", "product-introduction")
                    : NormalizeStoredPath(rawImage) ?? rawImage.Trim().Replace('\\', '/').TrimStart('/');

            return new ProductContentBlock
            {
                ClientId = string.IsNullOrWhiteSpace(block.Id) ? Guid.NewGuid().ToString("N") : block.Id.Trim(),
                Type = type,
                Text = block.Text?.Trim(),
                ImageUrl = imageUrl,
                Caption = block.Caption?.Trim(),
                SortOrder = block.SortOrder ?? index
            };
        });

        var blocks = await Task.WhenAll(tasks);
        foreach (var block in blocks)
        {
            product.ContentBlocks.Add(block);
        }
    }

    private static void ReplaceTags(Product product, List<string>? tags)
    {
        product.Tags.Clear();
        if (tags == null)
            return;

        foreach (var tag in tags)
        {
            if (int.TryParse(tag, out var tagId))
                product.Tags.Add(new ProductTag { TagId = tagId });
        }
    }

    private static void ReplaceSupplier(Product product, int supplierId)
    {
        product.Suppliers.Clear();
        if (supplierId > 0)
        {
            product.Suppliers.Add(new ProductSupplier { SupplierId = supplierId });
        }
    }

    private static void ReplaceBatchesAndStock(
        Product product,
        List<PriceDto>? prices,
        StockDto? stock,
        (int? SpaceId, int? ZoneId, int? ShelfId, Shelf? Shelf) resolvedLocation)
    {
        // Detach FK references from dependent stocks before clearing batches (DeleteBehavior.NoAction)
        foreach (var existingStock in product.Stocks)
        {
            existingStock.ProductInventoryBatchId = null;
            existingStock.ProductInventoryBatch = null;
        }
        product.Stocks.Clear();
        product.Batches.Clear();

        if (prices?.Any() == true)
        {
            var now = DateTime.UtcNow;
            var batchIndex = 0;
            foreach (var price in prices)
            {
                var batch = new ProductInventoryBatch
                {
                    BatchNumber = string.IsNullOrWhiteSpace(price.BatchNumber)
                        ? $"BATCH-{now:yyyyMMddHHmmss}-{++batchIndex}"
                        : price.BatchNumber.Trim(),
                    CostPrice = price.CostPrice,
                    SellingPrice = price.Amount,
                    Currency = string.IsNullOrWhiteSpace(price.Currency) ? "IRR" : price.Currency.Trim(),
                    PricingTier = string.IsNullOrWhiteSpace(price.PricingTier) ? "retail" : price.PricingTier.Trim(),
                    EffectiveDate = price.EffectiveDate == default ? now : price.EffectiveDate,
                    ExpiryDate = product.HasExpirationDate ? price.ExpiryDate : null,
                    Quantity = price.Quantity,
                    SoldQuantity = price.SoldQuantity ?? 0,
                    Notes = price.Notes?.Trim() ?? string.Empty
                };

                product.Batches.Add(batch);

                var remainingQuantity = Math.Max(batch.Quantity - batch.SoldQuantity, 0);
                if (remainingQuantity > 0)
                {
                    product.Stocks.Add(new ProductStock
                    {
                        ProductInventoryBatch = batch,
                        Quantity = remainingQuantity,
                        ReservedQuantity = 0,
                        ReorderThreshold = stock?.ReorderThreshold ?? product.ReorderLevel ?? 0,
                        MinimumStockLevel = stock?.ReorderThreshold ?? product.ReorderLevel ?? 0,
                        WarehouseId = stock?.WarehouseId,
                        SpaceId = resolvedLocation.SpaceId,
                        ZoneId = resolvedLocation.ZoneId,
                        ShelfId = resolvedLocation.ShelfId,
                        LocationNote = stock?.Location ?? product.StorageLocationNote ?? string.Empty
                    });
                }
            }

            if (product.Stocks.Count == 0 && stock?.Quantity is > 0)
            {
                var primaryBatch = product.Batches.FirstOrDefault();
                if (primaryBatch != null && primaryBatch.Quantity == 0)
                {
                    primaryBatch.Quantity = stock.Quantity.Value;
                }
                AddInitialStock(product, stock, resolvedLocation, primaryBatch);
            }
        }
        else if (stock?.Quantity is > 0)
        {
            var batch = new ProductInventoryBatch
            {
                BatchNumber = $"BATCH-{DateTime.UtcNow:yyyyMMddHHmmss}",
                CostPrice = 0,
                SellingPrice = 0,
                Currency = "IRR",
                PricingTier = "retail",
                EffectiveDate = DateTime.UtcNow,
                Quantity = stock.Quantity.Value,
                SoldQuantity = 0,
                Notes = string.Empty
            };
            product.Batches.Add(batch);
            AddInitialStock(product, stock, resolvedLocation, batch);
        }
    }

    private static void ReplaceStock(Product product, StockDto? stock, (int? SpaceId, int? ZoneId, int? ShelfId, Shelf? Shelf) resolvedLocation)
    {
        foreach (var existingStock in product.Stocks)
        {
            existingStock.ProductInventoryBatchId = null;
            existingStock.ProductInventoryBatch = null;
        }
        product.Stocks.Clear();
        AddInitialStock(product, stock, resolvedLocation);
    }

    private static void ReplaceAttributes(Product product, List<AttributeDto>? attributes)
    {
        product.Attributes.Clear();
        if (attributes == null)
            return;

        foreach (var attr in attributes)
            product.Attributes.Add(new ProductAttribute { Key = attr.Key, Value = attr.Value });
    }

    private static void ReplaceAttributeValues(Product product, List<ProductAttributeValueDto>? values)
    {
        product.AttributeValues.Clear();
        if (values == null)
            return;

        foreach (var value in values.Where(v => v.AttributeDefinitionId > 0))
        {
            product.AttributeValues.Add(new ProductAttributeValue
            {
                Product = product,
                AttributeDefinitionId = value.AttributeDefinitionId,
                StringValue = value.StringValue,
                IntValue = value.IntValue,
                DecimalValue = value.DecimalValue,
                BoolValue = value.BoolValue,
                DateValue = value.DateValue,
                AttributeOptionId = value.AttributeOptionId,
                AttributeOptionIds = value.AttributeOptionIds == null ? null : System.Text.Json.JsonSerializer.Serialize(value.AttributeOptionIds)
            });
        }
    }

    private static void ReplaceVariants(Product product, List<VariantDto>? variants)
    {
        product.VariantDefinitions.Clear();
        if (variants == null)
            return;

        foreach (var variant in variants)
        {
            var definition = new ProductVariantDefinition
            {
                Name = variant.Name,
                Type = variant.Type,
                Required = variant.Required ?? false,
                DisplayOrder = variant.DisplayOrder ?? 0
            };

            foreach (var option in variant.Options ?? Enumerable.Empty<VariantOptionDto>())
            {
                definition.Options.Add(new ProductVariantOption
                {
                    DisplayValue = option.Name ?? option.Value,
                    ActualValue = option.Value,
                    DisplayOrder = 0,
                    PriceAdjustment = option.PriceAdjustment,
                    StockQuantity = option.StockQuantity,
                    Sku = option.Sku,
                    IsAvailable = option.IsAvailable
                });
            }

            product.VariantDefinitions.Add(definition);
        }
    }

    private async Task<(int? SpaceId, int? ZoneId, int? ShelfId, Shelf? Shelf)> ResolveStockLocationAsync(StockDto? stock)
    {
        if (stock == null)
            return (null, null, null, null);

        Shelf? shelf = null;
        var resolvedSpaceId = stock.SpaceId;
        var resolvedZoneId = stock.ZoneId;

        if (stock.ShelfId.HasValue)
        {
            shelf = await _unitOfWork.Shelves.GetByIdAsync(stock.ShelfId.Value);
            if (shelf == null)
                throw new KeyNotFoundException($"Shelf with ID {stock.ShelfId.Value} not found.");

            if (resolvedSpaceId.HasValue && shelf.SpaceId != resolvedSpaceId.Value)
                throw new InvalidOperationException("Selected shelf does not belong to selected storage space.");

            if (resolvedZoneId.HasValue && shelf.ZoneId != resolvedZoneId.Value)
                throw new InvalidOperationException("Selected shelf does not belong to selected zone.");

            resolvedSpaceId ??= shelf.SpaceId;
            resolvedZoneId ??= shelf.ZoneId;
        }

        if (resolvedZoneId.HasValue)
        {
            var zone = await _unitOfWork.StorageZones.GetByIdAsync(resolvedZoneId.Value);
            if (zone == null)
                throw new KeyNotFoundException($"Storage zone with ID {resolvedZoneId.Value} not found.");

            if (resolvedSpaceId.HasValue && zone.SpaceId != resolvedSpaceId.Value)
                throw new InvalidOperationException("Selected zone does not belong to selected storage space.");

            resolvedSpaceId ??= zone.SpaceId;
        }

        if (resolvedSpaceId.HasValue)
        {
            var space = await _unitOfWork.StorageSpaces.GetByIdAsync(resolvedSpaceId.Value);
            if (space == null)
                throw new KeyNotFoundException($"Storage space with ID {resolvedSpaceId.Value} not found.");
        }

        return (resolvedSpaceId, resolvedZoneId, stock.ShelfId, shelf);
    }

    private static void AddInitialStock(
        Product product,
        StockDto? stock,
        (int? SpaceId, int? ZoneId, int? ShelfId, Shelf? Shelf) resolvedLocation,
        ProductInventoryBatch? batch = null)
    {
        if (stock?.Quantity is not > 0)
            return;

        product.Stocks.Add(new ProductStock
        {
            ProductInventoryBatch = batch,
            Quantity = stock.Quantity.Value,
            ReservedQuantity = 0,
            ReorderThreshold = stock.ReorderThreshold ?? product.ReorderLevel ?? 0,
            MinimumStockLevel = stock.ReorderThreshold ?? product.ReorderLevel ?? 0,
            WarehouseId = stock.WarehouseId,
            SpaceId = resolvedLocation.SpaceId,
            ZoneId = resolvedLocation.ZoneId,
            ShelfId = resolvedLocation.ShelfId,
            LocationNote = stock.Location ?? product.StorageLocationNote ?? string.Empty
        });
    }

    private async Task ApplyStorageUsageAsync(int quantityDelta, (int? SpaceId, int? ZoneId, int? ShelfId, Shelf? Shelf) resolvedLocation)
    {
        if (quantityDelta == 0)
            return;

        StorageSpace? space = null;
        if (resolvedLocation.SpaceId.HasValue)
        {
            space = await _unitOfWork.StorageSpaces.GetByIdAsync(resolvedLocation.SpaceId.Value);
            if (space != null && quantityDelta > 0 && space.Capacity > 0 && space.Used + quantityDelta > space.Capacity)
            {
                throw new InvalidOperationException($"Storage space '{space.Name}' capacity limit reached. Available capacity: {space.Capacity - space.Used}, requested: {quantityDelta}.");
            }
        }

        if (resolvedLocation.Shelf != null && quantityDelta > 0 && resolvedLocation.Shelf.Capacity > 0 && resolvedLocation.Shelf.Used + quantityDelta > resolvedLocation.Shelf.Capacity)
        {
            throw new InvalidOperationException($"Shelf '{resolvedLocation.Shelf.Name ?? resolvedLocation.Shelf.Code}' capacity limit reached. Available capacity: {resolvedLocation.Shelf.Capacity - resolvedLocation.Shelf.Used}, requested: {quantityDelta}.");
        }

        if (space != null)
        {
            space.Used = Math.Max(0, space.Used + quantityDelta);
            await _unitOfWork.StorageSpaces.UpdateAsync(space);
        }

        if (resolvedLocation.Shelf != null)
        {
            resolvedLocation.Shelf.Used = Math.Max(0, resolvedLocation.Shelf.Used + quantityDelta);
            await _unitOfWork.Shelves.UpdateAsync(resolvedLocation.Shelf);
        }
    }
}
