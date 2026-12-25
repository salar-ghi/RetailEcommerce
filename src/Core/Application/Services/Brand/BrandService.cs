using Application.DTOs;
using Application.Helper;
using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

public class BrandService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IImageHelper _imageHelper;
    private readonly IMemoryCache? _memoryCache;
    private readonly IRedisCacheService? _cacheService;
    private readonly IHomeCacheService? _homeCacheService;

    public BrandService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IImageHelper imageHelper,
        IMemoryCache? memoryCache = null,
        IRedisCacheService? cacheService = null,
        IHomeCacheService? homeCacheService = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _imageHelper = imageHelper;
        _memoryCache = memoryCache;
        _cacheService = cacheService;
        _homeCacheService = homeCacheService;
    }

    public async Task<IEnumerable<BrandDto>> GetAllBrandsAsync()
    {
        return await ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.BrandsAll,
            async () =>
            {
                var brands = await _unitOfWork.Brands.GetAllWithCategoryAsync();
                var brandDtos = _mapper.Map<List<BrandDto>>(brands);

                foreach (var dto in brandDtos)
                {
                    if (string.IsNullOrWhiteSpace(dto.Logo))
                        continue;

                    dto.Logo = NormalizeStoredPath(dto.Logo);
                }

                return brandDtos;
            },
            _memoryCache,
            _cacheService);
    }

    public async Task<BrandDto> GetBrandByIdAsync(int id)
    {
        return await ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.BrandById(id),
            async () =>
            {
                var brand = await GetBrandWithCategoriesAsync(id, asNoTracking: true);
                if (brand == null) throw new KeyNotFoundException($"Brand with ID {id} not found.");
                var dto = _mapper.Map<BrandDto>(brand);
                dto.Logo = NormalizeStoredPath(dto.Logo);
                return dto;
            },
            _memoryCache,
            _cacheService);
    }

    public async Task AddBrandAsync(BrandDto brandDto)
    {
        brandDto.Name = NormalizeName(brandDto.Name, nameof(brandDto.Name));

        if (await _unitOfWork.Brands.ExistsByNameAsync(brandDto.Name.ToLower()))
        {
            throw new ArgumentException($"Brand with name '{brandDto.Name}' already exists.");
        }

        if (!string.IsNullOrWhiteSpace(brandDto.Logo))
        {
            const string subFolder = "images/brands";
            brandDto.Logo = brandDto.Logo.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? await _imageHelper.SaveBase64Image(brandDto.Logo, subFolder, "brand")
                : NormalizeStoredPath(brandDto.Logo);
        }
        var brand = _mapper.Map<Brand>(brandDto);
        var categoryIds = brandDto.CategoryIds.Count > 0
            ? brandDto.CategoryIds
            : brandDto.Categories.Select(category => category.Id);

        foreach (var categoryId in categoryIds.Distinct())
        {
            brand.BrandCategories.Add(new BrandCategory
            {
                CategoryId = categoryId
            });
        }
        await _unitOfWork.Brands.AddAsync(brand);
        await _unitOfWork.SaveChangesAsync();
        await InvalidateBrandCachesAsync(brand.Id);
    }

    public async Task<BrandDto> UpdateBrandAsync(BrandUpdateDto brandDto)
    {
        var brand = await GetBrandWithCategoriesAsync(brandDto.Id);
        if (brand == null) throw new KeyNotFoundException($"Brand with ID {brandDto.Id} not found.");

        brandDto.Name = NormalizeName(brandDto.Name, nameof(brandDto.Name));

        if (await _unitOfWork.Brands.ExistsByNameAsync(brandDto.Name.ToLower(), brandDto.Id))
        {
            throw new ArgumentException($"Brand with name '{brandDto.Name}' already exists.");
        }

        const string subFolder = "images/brands";
        if (!string.IsNullOrWhiteSpace(brandDto.Logo) &&
            brandDto.Logo.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            brandDto.Logo = await _imageHelper.SaveBase64ImageIfChanged(
                brandDto.Logo,
                brand.ImageUrl,
                subFolder,
                "brand");
        }
        else if (string.IsNullOrWhiteSpace(brandDto.Logo))
        {
            brandDto.Logo = NormalizeStoredPath(brand.ImageUrl) ?? brand.ImageUrl;
        }
        else
        {
            brandDto.Logo = NormalizeStoredPath(brandDto.Logo) ?? brand.ImageUrl;
        }

        _mapper.Map(brandDto, brand);
        UpdateBrandCategories(brand, brandDto);
        await _unitOfWork.SaveChangesAsync();
        await InvalidateBrandCachesAsync(brand.Id);

        var updatedBrand = await GetBrandWithCategoriesAsync(brandDto.Id, asNoTracking: true)
            ?? throw new KeyNotFoundException($"Brand with ID {brandDto.Id} not found.");

        var updatedDto = _mapper.Map<BrandDto>(updatedBrand);
        updatedDto.Logo = NormalizeStoredPath(updatedDto.Logo);
        return updatedDto;
    }

    private string? NormalizeStoredPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;

        var helperNormalized = _imageHelper.NormalizeMediaPath(value);
        if (!string.IsNullOrWhiteSpace(helperNormalized))
            return helperNormalized;

        return value.Trim().Replace('\\', '/').TrimStart('/');
    }

    public async Task DeleteBrandAsync(int id)
    {
        var brand = await _unitOfWork.Brands.GetByIdAsync(id);
        if (brand != null)
        {
            await _unitOfWork.Brands.DeleteAsync(brand);
            await _unitOfWork.SaveChangesAsync();
            await InvalidateBrandCachesAsync(id);
        }
    }

    public async Task<IEnumerable<BrandDto>> SearchBrandsByNameAsync(string name)
    {
        var brands = await _unitOfWork.Brands.SearchByNameAsync(name);
        var dtos = _mapper.Map<List<BrandDto>>(brands);
        foreach (var dto in dtos)
        {
            dto.Logo = NormalizeStoredPath(dto.Logo);
        }
        return dtos;
    }

    public async Task<IEnumerable<BrandDto>> SearchBrandsByDescriptionAsync(string description)
    {
        var brands = await _unitOfWork.Brands.SearchByDescriptionAsync(description);
        var dtos = _mapper.Map<List<BrandDto>>(brands);
        foreach (var dto in dtos)
        {
            dto.Logo = NormalizeStoredPath(dto.Logo);
        }
        return dtos;
    }

    private async Task InvalidateBrandCachesAsync(int brandId)
    {
        await ReferenceCacheHelper.InvalidateBrandsAsync(_memoryCache, _cacheService, brandId);
        _homeCacheService?.Invalidate();
        if (_homeCacheService != null)
        {
            await _homeCacheService.ClearDistributedAsync();
        }
    }

    private static void UpdateBrandCategories(Brand brand, BrandUpdateDto brandDto)
    {
        if (brandDto.CategoryIds == null && brandDto.Categories == null)
        {
            return;
        }

        var requestedCategoryIds = brandDto.CategoryIds is not null
            ? brandDto.CategoryIds
            : brandDto.Categories?.Select(category => category.Id) ?? [];
        var requestedCategoryIdSet = requestedCategoryIds
            .Distinct()
            .ToHashSet();

        var categoriesToRemove = brand.BrandCategories
            .Where(brandCategory => !requestedCategoryIdSet.Contains(brandCategory.CategoryId))
            .ToList();

        foreach (var categoryToRemove in categoriesToRemove)
        {
            brand.BrandCategories.Remove(categoryToRemove);
        }

        var existingCategoryIds = brand.BrandCategories
            .Select(brandCategory => brandCategory.CategoryId)
            .ToHashSet();

        foreach (var categoryId in requestedCategoryIdSet.Where(categoryId => !existingCategoryIds.Contains(categoryId)))
        {
            brand.BrandCategories.Add(new BrandCategory
            {
                BrandId = brand.Id,
                CategoryId = categoryId
            });
        }
    }

    private async Task<Brand?> GetBrandWithCategoriesAsync(int id, bool asNoTracking = false)
    {
        return await _unitOfWork.Brands.GetByIdWithCategoryAsync(id, asNoTracking);
    }

    private static string NormalizeName(string name, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Brand name is required.", parameterName);
        }

        return name.Trim();
    }
}
