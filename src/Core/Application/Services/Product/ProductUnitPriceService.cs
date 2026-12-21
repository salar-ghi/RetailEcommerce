using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;
public class ProductUnitPriceService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IHomeCacheService? _homeCacheService;
    private readonly IRedisCacheService? _cacheService;
    private readonly IMemoryCache? _memoryCache;

    public ProductUnitPriceService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IHomeCacheService? homeCacheService = null,
        IRedisCacheService? cacheService = null,
        IMemoryCache? memoryCache = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _homeCacheService = homeCacheService;
        _cacheService = cacheService;
        _memoryCache = memoryCache;
    }

    public async Task<IEnumerable<ProductUnitPriceDto>> GetAllUnitPricesAsync()
    {
        var unitPrices = await _unitOfWork.ProductUnitPrices.GetAllAsync();
        return _mapper.Map<IEnumerable<ProductUnitPriceDto>>(unitPrices);
    }

    public async Task<ProductUnitPriceDto> GetUnitPriceByIdAsync(int id)
    {
        var unitPrice = await _unitOfWork.ProductUnitPrices.GetByIdAsync(id);
        if (unitPrice == null) throw new KeyNotFoundException($"UnitPrice with ID {id} not found.");
        return _mapper.Map<ProductUnitPriceDto>(unitPrice);
    }

    public async Task AddUnitPriceAsync(ProductUnitPriceDto unitPriceDto)
    {
        var unitPrice = _mapper.Map<ProductUnitPrice>(unitPriceDto);
        if (string.IsNullOrWhiteSpace(unitPrice.Currency))
        {
            unitPrice.Currency = "IRR";
        }
        await _unitOfWork.ProductUnitPrices.AddAsync(unitPrice);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(unitPrice.ProductId, _homeCacheService, _cacheService, _memoryCache);
    }

    public async Task UpdateUnitPriceAsync(ProductUnitPriceDto unitPriceDto)
    {
        var unitPrice = await _unitOfWork.ProductUnitPrices.GetByIdAsync(unitPriceDto.Id);
        if (unitPrice == null) throw new KeyNotFoundException($"UnitPrice with ID {unitPriceDto.Id} not found.");
        _mapper.Map(unitPriceDto, unitPrice);
        await _unitOfWork.ProductUnitPrices.UpdateAsync(unitPrice);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(unitPrice.ProductId, _homeCacheService, _cacheService, _memoryCache);
    }

    public async Task DeleteUnitPriceAsync(int id)
    {
        var unitPrice = await _unitOfWork.ProductUnitPrices.GetByIdAsync(id);
        if (unitPrice != null)
        {
            await _unitOfWork.ProductUnitPrices.DeleteAsync(unitPrice);
            await _unitOfWork.SaveChangesAsync();
            await ProductStockHelper.InvalidateProductCachesAsync(unitPrice.ProductId, _homeCacheService, _cacheService, _memoryCache);
        }
    }

    public async Task<IEnumerable<ProductUnitPriceDto>> SearchUnitPricesByProductIdAsync(int productId)
    {
        var unitPrices = await _unitOfWork.ProductUnitPrices.GetByProductIdAsync(productId);
        return _mapper.Map<IEnumerable<ProductUnitPriceDto>>(unitPrices);
    }

    public async Task<IEnumerable<ProductUnitPriceDto>> SearchUnitPricesByPriceRangeAsync(decimal minPrice, decimal maxPrice)
    {
        var unitPrices = await _unitOfWork.ProductUnitPrices.SearchByPriceRangeAsync(minPrice, maxPrice);
        return _mapper.Map<IEnumerable<ProductUnitPriceDto>>(unitPrices);
    }
}