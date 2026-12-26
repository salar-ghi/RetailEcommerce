using System.Threading;
using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

public class BannerPlacementService : IBannerPlacementService
{
    private static readonly SemaphoreSlim _syncLock = new(1, 1);
    private static volatile bool _syncedOnce;

    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IMemoryCache? _memoryCache;
    private readonly IRedisCacheService? _cacheService;
    private readonly IHomeCacheService? _homeCacheService;

    public BannerPlacementService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IMemoryCache? memoryCache = null,
        IRedisCacheService? cacheService = null,
        IHomeCacheService? homeCacheService = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _memoryCache = memoryCache;
        _cacheService = cacheService;
        _homeCacheService = homeCacheService;
    }


    public static void ResetSyncGuardForTesting()
    {
        _syncedOnce = false;
    }

    public async Task SyncPlacementsWithEnumAsync()
    {
        if (_syncedOnce)
        {
            return;
        }

        await _syncLock.WaitAsync();
        try
        {
            if (_syncedOnce)
            {
                return;
            }

            var existingPlacements = await _unitOfWork.BannerPlacements.GetAllAsync();
            var existingCodes = existingPlacements.Select(x => x.Code).ToHashSet();

            var enumCodes = Enum.GetValues(typeof(BannerPageCode))
                .Cast<BannerPageCode>();

            var addedCount = 0;
            foreach (var code in enumCodes)
            {
                if (!existingCodes.Contains(code))
                {
                    var placement = new BannerPlacement
                    {
                        Name = code.ToString().Replace("_", " "),
                        Code = code,
                        CreatedTime = DateTime.UtcNow
                    };

                    await _unitOfWork.BannerPlacements.AddAsync(placement);
                    addedCount++;
                }
            }

            if (addedCount > 0)
            {
                await _unitOfWork.SaveChangesAsync();
                await InvalidatePlacementCachesAsync();
            }

            _syncedOnce = true;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<IEnumerable<BannerPlacementDto>> GetAllAsync()
    {
        return await ReferenceCacheHelper.GetOrCreateAsync(
            ReferenceCacheKeys.BannerPlacementsAll,
            async () =>
            {
                var placements = await _unitOfWork.BannerPlacements.GetAllAsync();
                return _mapper.Map<List<BannerPlacementDto>>(placements);
            },
            _memoryCache,
            _cacheService);
    }

    public async Task<BannerPlacementDto?> GetByIdAsync(int id)
    {
        var cached = await ReferenceCacheHelper.GetOrCreateAsync<BannerPlacementDto?>(
            ReferenceCacheKeys.BannerPlacementById(id),
            async () =>
            {
                var placement = await _unitOfWork.BannerPlacements.GetByIdAsync(id);
                return placement == null ? null : _mapper.Map<BannerPlacementDto>(placement);
            },
            _memoryCache,
            _cacheService);
        return cached;
    }

    public async Task<BannerPlacementDto> CreateAsync(CreateBannerPlacementDto dto)
    {
        var existing = await _unitOfWork.BannerPlacements.GetByCodeAsync(dto.Code);
        if (existing != null)
            throw new InvalidOperationException($"Banner placement code '{dto.Code}' already exists.");

        var placement = _mapper.Map<BannerPlacement>(dto);
        await _unitOfWork.BannerPlacements.AddAsync(placement);
        await _unitOfWork.SaveChangesAsync();
        await InvalidatePlacementCachesAsync(placement.Id);
        return _mapper.Map<BannerPlacementDto>(placement);
    }

    public async Task DeleteAsync(int id)
    {
        var placement = await _unitOfWork.BannerPlacements.GetByIdAsync(id);
        if (placement == null)
            throw new KeyNotFoundException($"Placement with id {id} was not found.");

        // Check if used by banners before delete, or cascade
        await _unitOfWork.BannerPlacements.DeleteAsync(placement);
        await _unitOfWork.SaveChangesAsync();
        await InvalidatePlacementCachesAsync(id);
    }

    private async Task InvalidatePlacementCachesAsync(int? placementId = null)
    {
        await ReferenceCacheHelper.InvalidateBannersAsync(_memoryCache, _cacheService, placementId: placementId);
        _homeCacheService?.Invalidate();
        if (_homeCacheService != null)
        {
            await _homeCacheService.ClearDistributedAsync();
        }
    }
}