using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

public class CategoryService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IImageHelper _imageHelper;
    private readonly IBannerService? _bannerService;
    private readonly CategoryAttributeService? _categoryAttributeService;
    private readonly IMemoryCache? _memoryCache;
    private readonly IRedisCacheService? _cacheService;
    private readonly IHomeCacheService? _homeCacheService;

    public CategoryService(
        IUnitOfWork unitOfWork,
        ICurrentUserService currentUserService, 
        IMapper mapper,
        IImageHelper imageHelper,
        IBannerService? bannerService = null,
        CategoryAttributeService? categoryAttributeService = null,
        IMemoryCache? memoryCache = null,
        IRedisCacheService? cacheService = null,
        IHomeCacheService? homeCacheService = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _imageHelper = imageHelper;
        _bannerService = bannerService;
        _categoryAttributeService = categoryAttributeService;
        _memoryCache = memoryCache;
        _cacheService = cacheService;
        _homeCacheService = homeCacheService;
    }

    public async Task<CategoryPageDataDto> GetCategoryPageDataAsync(
        string categorySearch,
        int page = ProductCardQueryHelper.DefaultPage,
        int pageSize = ProductCardQueryHelper.DefaultPageSize,
        string? search = null,
        string? sort = null)
    {
        var (normalizedPage, normalizedPageSize) = ProductCardQueryHelper.NormalizePagination(page, pageSize);
        var result = new CategoryPageDataDto
        {
            Page = normalizedPage,
            PageSize = normalizedPageSize
        };

        if (string.IsNullOrWhiteSpace(categorySearch))
        {
            return result;
        }

        var allCategories = await LoadCategoryLookupAsync();

        var (matchedCategory, categoryIds) = CategorySlugResolver.Resolve(allCategories, categorySearch);

        if (matchedCategory != null)
        {
            result.Category = new CategoryDto
            {
                Id = matchedCategory.Id,
                Name = matchedCategory.Name,
                Description = matchedCategory.Description ?? string.Empty,
                ParentId = matchedCategory.ParentId,
                Image = NormalizeStoredPath(matchedCategory.ImageUrl) ?? string.Empty,
                CreatedAt = matchedCategory.CreatedTime
            };
        }

        if (categoryIds.Count == 0)
        {
            return result;
        }

        var productsQuery = _unitOfWork.Products.GetAll(p => !p.IsDeleted && p.IsActive)
            .AsNoTracking()
            .Where(p => categoryIds.Contains(p.CategoryId));

        productsQuery = ProductCardQueryHelper.ApplySearchFilter(productsQuery, search);
        result.TotalCount = await productsQuery.CountAsync();

        var pagedQuery = ProductCardQueryHelper.ApplySort(productsQuery, sort)
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize);

        var productCards = await ProductCardQueryHelper.ProjectToProductCardsAsync(
            pagedQuery,
            _imageHelper,
            includeContentBlocks: true);
        await ProductCardQueryHelper.AttachFilterableSpecsAsync(productCards, _unitOfWork.Products);
        result.Products = productCards;

        var categoryAttributeService = _categoryAttributeService ?? new CategoryAttributeService(_unitOfWork, _mapper, _memoryCache, _cacheService);
        var defs = await categoryAttributeService.GetCategoryAttributeDefinitionsAsync(categoryIds);
        result.AttributeDefinitions = defs.DistinctBy(a => a.Id).ToList();

        if (_bannerService != null)
        {
            try
            {
                var banners = await _bannerService.GetByPlacementAsync(BannerPageCode.CATEGORY);
                result.Banners = banners.ToList();
            }
            catch
            {
                result.Banners = new List<BannerDto>();
            }
        }

        return result;
    }

    private string? NormalizeStoredPath(string? value)
    {
        return ProductCardQueryHelper.NormalizeStoredPath(value, _imageHelper);
    }

    private Task<List<CategoryLookupItem>> LoadCategoryLookupAsync()
    {
        return ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.CategoriesLookup,
            () => _unitOfWork.Categories.GetAll(c => !c.IsDeleted)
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
            _cacheService);
    }

    public async Task<IEnumerable<CategoryDto>> GetAllCategoriesAsync()
    {
        return await ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.CategoriesAll,
            async () =>
            {
                var categories = await _unitOfWork.Categories.GetAllAsync();
                var dtos = _mapper.Map<List<CategoryDto>>(categories);
                foreach (var dto in dtos)
                {
                    dto.Image = NormalizeStoredPath(dto.Image) ?? string.Empty;
                }
                return dtos;
            },
            _memoryCache,
            _cacheService);
    }

    public async Task<List<CategoryDetailsDto>> GetAllCategoriesWithDetailsAsync()
    {
        return await ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.CategoriesDetails,
            async () =>
            {
                var data = _unitOfWork.Categories.GetAll(z => z.IsDeleted == false).AsNoTracking();
                var categories = await data
                    .ProjectToType<CategoryDetailsDto>(_mapper.Config)
                    .OrderBy(z => z.Name)
                    .ToListAsync();

                foreach (var dto in categories)
                {
                    if (!string.IsNullOrWhiteSpace(dto.Image))
                    {
                        dto.Image = NormalizeStoredPath(dto.Image) ?? string.Empty;
                    }

                    if (dto.Brands != null)
                    {
                        foreach (var brand in dto.Brands)
                        {
                            brand.Logo = NormalizeStoredPath(brand.Logo);
                        }
                    }
                }

                return categories;
            },
            _memoryCache,
            _cacheService);
    }

    public async Task<List<CategoryDto>> GetCategoriesWithProductCount()
    {
        return await ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.CategoriesWithCounts,
            async () =>
            {
                var categories = await _unitOfWork.Categories.GetAllAsync();
                var productCounts = await _unitOfWork.Products.GetProductCountsGroupedByCategoryAsync();

                return categories.Select(category => new CategoryDto
                {
                    Id = category.Id,
                    Name = category.Name,
                    Description = category.Description,
                    ParentId = category.ParentId,
                    Image = NormalizeStoredPath(category.ImageUrl) ?? string.Empty,
                    ProductCount = productCounts.TryGetValue(category.Id, out var count) ? count : 0,
                    CreatedAt = category.CreatedTime
                }).ToList();
            },
            _memoryCache,
            _cacheService);
    }

    public async Task<CategoryDto> GetCategoryByIdAsync(int id)
    {
        return await ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.CategoryById(id),
            async () =>
            {
                var category = await _unitOfWork.Categories.GetByIdAsync(id);
                if (category == null) throw new KeyNotFoundException($"Category with ID {id} not found.");
                var dto = _mapper.Map<CategoryDto>(category);
                dto.Image = NormalizeStoredPath(dto.Image) ?? string.Empty;
                return dto;
            },
            _memoryCache,
            _cacheService);
    }

    public async Task AddCategoryAsync(CategoryDto categoryDto)
    {
        categoryDto.Name = NormalizeName(categoryDto.Name, nameof(categoryDto.Name));

        if (await _unitOfWork.Categories.ExistsByNameAsync(categoryDto.Name.ToLower()))
        {
            throw new ArgumentException($"Category with name '{categoryDto.Name}' already exists.");
        }

        if (!string.IsNullOrWhiteSpace(categoryDto.Image))
        {
            const string subFolder = "images/categories";
            categoryDto.Image = categoryDto.Image.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? await _imageHelper.SaveBase64Image(categoryDto.Image, subFolder, "category")
                : NormalizeStoredPath(categoryDto.Image) ?? string.Empty;
        }

        var category = _mapper.Map<Category>(categoryDto);
        await _unitOfWork.Categories.AddAsync(category);
        await _unitOfWork.SaveChangesAsync();
        await InvalidateCategoryCachesAsync(category.Id);
    }

    public async Task UpdateCategoryAsync(CategoryDto categoryDto)
    {
        var category = await _unitOfWork.Categories.GetByIdAsync(categoryDto.Id);
        if (category == null) throw new KeyNotFoundException($"Category with ID {categoryDto.Id} not found.");

        categoryDto.Name = NormalizeName(categoryDto.Name, nameof(categoryDto.Name));

        if (await _unitOfWork.Categories.ExistsByNameAsync(categoryDto.Name.ToLower(), categoryDto.Id))
        {
            throw new ArgumentException($"Category with name '{categoryDto.Name}' already exists.");
        }

        const string subFolder = "images/categories";
        if (!string.IsNullOrWhiteSpace(categoryDto.Image) &&
            categoryDto.Image.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            categoryDto.Image = await _imageHelper.SaveBase64ImageIfChanged(
                categoryDto.Image,
                category.ImageUrl,
                subFolder,
                "category");
        }
        else if (string.IsNullOrWhiteSpace(categoryDto.Image))
        {
            categoryDto.Image = NormalizeStoredPath(category.ImageUrl) ?? category.ImageUrl ?? string.Empty;
        }
        else
        {
            categoryDto.Image = NormalizeStoredPath(categoryDto.Image) ?? category.ImageUrl ?? string.Empty;
        }

        _mapper.Map(categoryDto, category);
        await _unitOfWork.Categories.UpdateAsync(category);
        await _unitOfWork.SaveChangesAsync();
        await InvalidateCategoryCachesAsync(category.Id);
    }

    public async Task DeleteCategoryAsync(int id)
    {
        var category = await _unitOfWork.Categories.GetByIdAsync(id);
        if (category != null)
        {
            await _unitOfWork.Categories.DeleteAsync(category);
            await _unitOfWork.SaveChangesAsync();
            await InvalidateCategoryCachesAsync(id);
        }
    }

    public async Task<IEnumerable<CategoryDto>> SearchCategoriesByNameAsync(string name)
    {
        var categories = await _unitOfWork.Categories.SearchByNameAsync(name);
        var dtos = _mapper.Map<List<CategoryDto>>(categories);
        foreach (var dto in dtos)
        {
            dto.Image = NormalizeStoredPath(dto.Image) ?? string.Empty;
        }
        return dtos;
    }

    public async Task<IEnumerable<CategoryDto>> SearchCategoriesByDescriptionAsync(string description)
    {
        var categories = await _unitOfWork.Categories.SearchByDescriptionAsync(description);
        var dtos = _mapper.Map<List<CategoryDto>>(categories);
        foreach (var dto in dtos)
        {
            dto.Image = NormalizeStoredPath(dto.Image) ?? string.Empty;
        }
        return dtos;
    }

    private async Task InvalidateCategoryCachesAsync(int categoryId)
    {
        await ReferenceCacheHelper.InvalidateCategoriesAsync(_memoryCache, _cacheService, categoryId);
        _homeCacheService?.Invalidate();
        if (_homeCacheService != null)
        {
            await _homeCacheService.ClearDistributedAsync();
        }
    }

    private static string NormalizeName(string name, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Category name is required.", parameterName);
        }

        return name.Trim();
    }
}
