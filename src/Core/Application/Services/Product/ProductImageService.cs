using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

public class ProductImageService
{
    private const string ProductImageSubFolder = "images/products";
    private const string ProductImagePrefix = "product";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IImageHelper? _imageHelper;
    private readonly IHomeCacheService? _homeCacheService;
    private readonly IRedisCacheService? _cacheService;
    private readonly IMemoryCache? _memoryCache;

    public ProductImageService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IImageHelper? imageHelper = null,
        IHomeCacheService? homeCacheService = null,
        IRedisCacheService? cacheService = null,
        IMemoryCache? memoryCache = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _imageHelper = imageHelper;
        _homeCacheService = homeCacheService;
        _cacheService = cacheService;
        _memoryCache = memoryCache;
    }

    public async Task<IEnumerable<ProductImageDto>> GetAllImagesAsync()
    {
        var images = await _unitOfWork.ProductImages.GetAllAsync();
        var dtos = _mapper.Map<List<ProductImageDto>>(images);
        NormalizeImageDtos(dtos);
        return dtos;
    }

    public async Task<ProductImageDto> GetImageByIdAsync(int id)
    {
        var image = await _unitOfWork.ProductImages.GetByIdAsync(id);
        if (image == null) throw new KeyNotFoundException($"Image with ID {id} not found.");
        var dto = _mapper.Map<ProductImageDto>(image);
        NormalizeImageDto(dto);
        return dto;
    }

    public async Task AddImageAsync(ProductImageDto imageDto)
    {
        imageDto.ImageUrl = await ResolveImageUrlAsync(imageDto.ImageUrl);
        var image = _mapper.Map<ProductImage>(imageDto);
        await _unitOfWork.ProductImages.AddAsync(image);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(image.ProductId, _homeCacheService, _cacheService, _memoryCache);
        imageDto.Id = (int)image.Id;
    }

    public async Task UpdateImageAsync(ProductImageDto imageDto)
    {
        var image = await _unitOfWork.ProductImages.GetByIdAsync(imageDto.Id);
        if (image == null) throw new KeyNotFoundException($"Image with ID {imageDto.Id} not found.");
        imageDto.ImageUrl = await ResolveImageUrlAsync(imageDto.ImageUrl, image.ImageUrl);
        _mapper.Map(imageDto, image);
        await _unitOfWork.ProductImages.UpdateAsync(image);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(image.ProductId, _homeCacheService, _cacheService, _memoryCache);
    }

    public async Task DeleteImageAsync(int id)
    {
        var image = await _unitOfWork.ProductImages.GetByIdAsync(id);
        if (image != null)
        {
            await _unitOfWork.ProductImages.DeleteAsync(image);
            await _unitOfWork.SaveChangesAsync();
            await ProductStockHelper.InvalidateProductCachesAsync(image.ProductId, _homeCacheService, _cacheService, _memoryCache);
        }
    }

    public async Task<IEnumerable<ProductImageDto>> SearchImagesByProductIdAsync(int productId)
    {
        var images = await _unitOfWork.ProductImages.GetByProductIdAsync(productId);
        var dtos = _mapper.Map<List<ProductImageDto>>(images);
        NormalizeImageDtos(dtos);
        return dtos;
    }

    public async Task<IEnumerable<ProductImageDto>> SearchImagesByPrimaryAsync(bool isPrimary)
    {
        var images = await _unitOfWork.ProductImages.SearchByPrimaryAsync(isPrimary);
        var dtos = _mapper.Map<List<ProductImageDto>>(images);
        NormalizeImageDtos(dtos);
        return dtos;
    }

    private async Task<string> ResolveImageUrlAsync(string? imageUrl, string? existingImageUrl = null)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
            return existingImageUrl ?? string.Empty;

        if (_imageHelper != null && imageUrl.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrWhiteSpace(existingImageUrl)
                ? await _imageHelper.SaveBase64Image(imageUrl, ProductImageSubFolder, ProductImagePrefix)
                : await _imageHelper.SaveBase64ImageIfChanged(imageUrl, existingImageUrl, ProductImageSubFolder, ProductImagePrefix);
        }

        return NormalizePath(imageUrl) ?? existingImageUrl ?? string.Empty;
    }

    private void NormalizeImageDtos(IEnumerable<ProductImageDto> dtos)
    {
        foreach (var dto in dtos)
        {
            NormalizeImageDto(dto);
        }
    }

    private void NormalizeImageDto(ProductImageDto dto)
    {
        dto.ImageUrl = NormalizePath(dto.ImageUrl) ?? string.Empty;
    }

    private string? NormalizePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;

        var helperNormalized = _imageHelper?.NormalizeMediaPath(value);
        if (!string.IsNullOrWhiteSpace(helperNormalized))
            return helperNormalized;

        return value.Trim().Replace('\\', '/').TrimStart('/');
    }
}
