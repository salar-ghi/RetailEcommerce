using Application.DTOs;

namespace Application.Services;

public class BannerService : IBannerService
{
    private const string BannerImageSubFolder = "images/banners";
    private const string DesktopImagePrefix = "banner-desktop";
    private const string MobileImagePrefix = "banner-mobile";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IImageHelper _imageHelper;

    public BannerService(
        IUnitOfWork unitOfWork,
        IMapper mapper, IImageHelper imageHelper)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _imageHelper = imageHelper;
    }

    public async Task<int> CreateAsync(CreateBannerDto dto)
    {
        var requestedPlacementIds = NormalizePlacementIds(dto.PlacementIds);
        if (requestedPlacementIds.Count == 0)
            throw new ArgumentException("At least one Placement is required.");

        var placements = await _unitOfWork.BannerPlacements.GetAllByIdsAsync(requestedPlacementIds);

        if (placements.Count != requestedPlacementIds.Count)
            throw new KeyNotFoundException("Some placements not found.");

        var banner = _mapper.Map<Banner>(dto);
        if (!string.IsNullOrWhiteSpace(dto.ImageUrl))
            banner.ImageUrl = await _imageHelper.SaveBase64Image(dto.ImageUrl, BannerImageSubFolder, DesktopImagePrefix);

        banner.MobileImageUrl = !string.IsNullOrWhiteSpace(dto.MobileImageUrl)
            ? await _imageHelper.SaveBase64Image(dto.MobileImageUrl, BannerImageSubFolder, MobileImagePrefix)
            : null;

        foreach (var placement in placements)
        {
            banner.BannerPlacementMaps.Add(new BannerPlacementMap
            {
                PlacementId = placement.Id,
            });
        }
        await _unitOfWork.Banners.AddAsync(banner);
        await _unitOfWork.SaveChangesAsync();
        return banner.Id;
    }

    public async Task DeleteAsync(int id)
    {
        var banner = await _unitOfWork.Banners.GetByIdAsync(id);
        if (banner == null)
            throw new KeyNotFoundException($"Banner with id {id} was not found.");

        // Soft delete
        banner.IsDeleted = true;
        await _unitOfWork.Banners.UpdateAsync(banner);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<BannerDto>> GetAllAsync()
    {
        var banners = await _unitOfWork.Banners.GetAllWithPlacementsAsync();
        var result = _mapper.Map<List<BannerDto>>(banners);

        await PopulateBannerImagesBase64Async(result);

        return result;
    }

    public async Task<BannerDto> GetByIdAsync(int id)
    {
        var banner = await _unitOfWork.Banners.GetByIdWithPlacesAsync(id);
        if (banner == null)
            throw new KeyNotFoundException($"Banner with id {id} was not found.");

        var dto = _mapper.Map<BannerDto>(banner);
        if (!string.IsNullOrWhiteSpace(dto.ImageUrl))
            dto.ImageUrl = await _imageHelper.GetImageBase64(dto.ImageUrl);

        if (!string.IsNullOrWhiteSpace(dto.MobileImageUrl))
            dto.MobileImageUrl = await _imageHelper.GetImageBase64(dto.MobileImageUrl);

        return dto;
    }

    public async Task<IEnumerable<BannerDto>> GetActiveAsync()
    {
        var banners = await _unitOfWork.Banners.GetAllActiveAsync();
        var result = _mapper.Map<List<BannerDto>>(banners);
        await PopulateBannerImagesBase64Async(result);
        return result;
    }

    public async Task<IEnumerable<BannerDto>> GetByPlacementAsync(BannerPageCode placementKey)
    {
        var bannerQuery = await _unitOfWork.Banners
            .GetActiveBannersByPlacementAsync(placementKey);
        var banners = _mapper.Map<IEnumerable<BannerDto>>(bannerQuery).ToList();
        await PopulateBannerImagesBase64Async(banners);
        return banners;
    }

    public async Task<BannerDto> UpdateStatusAsync(int id, bool isActive)
    {
        var banner = await _unitOfWork.Banners.GetByIdWithPlacesAsync(id);
        if (banner == null)
            throw new KeyNotFoundException($"Banner with id {id} was not found.");

        banner.IsActive = isActive;
        banner.ModifiedTime = DateTime.UtcNow;

        await _unitOfWork.Banners.UpdateAsync(banner);
        await _unitOfWork.SaveChangesAsync();

        return _mapper.Map<BannerDto>(banner);
    }

    public async Task UpdateAsync(UpdateBannerDto dto)
    {
        var banner = await _unitOfWork.Banners.GetByIdWithAllPlacementMapsAsync(dto.Id);
        if (banner == null)
            throw new KeyNotFoundException($"Banner with id {dto.Id} was not found.");

        var shouldUpdatePlacements = ShouldUpdatePlacements(dto);
        var requestedPlacementIds = shouldUpdatePlacements
            ? GetRequestedPlacementIds(dto)
            : new List<int>();

        if (shouldUpdatePlacements && requestedPlacementIds.Count == 0)
            throw new ArgumentException("At least one Placement is required.");

        var oldImage = banner.ImageUrl;
        var oldMobileImage = banner.MobileImageUrl;

        ApplyBannerUpdates(banner, dto);
        banner.ImageUrl = await ResolveBannerImageUrlAsync(dto.ImageUrl, oldImage, DesktopImagePrefix);
        banner.MobileImageUrl = await ResolveOptionalBannerImageUrlAsync(dto.MobileImageUrl, oldMobileImage, MobileImagePrefix);

        await _unitOfWork.Banners.UpdateAsync(banner);

        if (shouldUpdatePlacements)
            await UpdateBannerPlacementMapsAsync(banner, requestedPlacementIds);

        await _unitOfWork.SaveChangesAsync();
        await DeleteReplacedBannerImagesAsync(
            new[] { oldImage, oldMobileImage },
            new[] { banner.ImageUrl, banner.MobileImageUrl },
            banner.Id);
    }

    private static void ApplyBannerUpdates(Banner banner, UpdateBannerDto dto)
    {
        banner.Name = dto.Name;
        banner.Description = dto.Description;
        banner.AltText = dto.AltText;
        banner.Link = dto.Link;
        banner.CallToActionText = dto.CallToActionText;
        banner.Type = dto.Type;
        banner.Size = dto.Size;
        banner.StartDate = dto.StartDate;
        banner.EndDate = dto.EndDate;
        banner.IsActive = dto.IsActive;
        banner.Priority = dto.Priority;
        banner.ModifiedTime = DateTime.UtcNow;
    }

    private async Task PopulateBannerImagesBase64Async(IList<BannerDto> banners)
    {
        var imagePaths = banners
            .SelectMany(banner => new[] { banner.ImageUrl, banner.MobileImageUrl })
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path!)
            .Distinct()
            .ToList();

        if (imagePaths.Count == 0)
            return;

        var imageMap = await _imageHelper.GetImagesBase64Async(imagePaths)
            ?? new Dictionary<string, string>();

        foreach (var dto in banners)
        {
            if (!string.IsNullOrWhiteSpace(dto.ImageUrl))
                dto.ImageUrl = imageMap.TryGetValue(dto.ImageUrl, out var base64) ? base64 : null!;

            if (!string.IsNullOrWhiteSpace(dto.MobileImageUrl))
                dto.MobileImageUrl = imageMap.TryGetValue(dto.MobileImageUrl, out var mobileBase64) ? mobileBase64 : null;
        }
    }

    private static bool IsDataUrl(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) &&
               value.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> ResolveBannerImageUrlAsync(string? requestedImageUrl, string? oldImageUrl, string imagePrefix)
    {
        if (IsDataUrl(requestedImageUrl))
        {
            return await _imageHelper.SaveBase64ImageIfChanged(
                requestedImageUrl!,
                oldImageUrl,
                BannerImageSubFolder,
                imagePrefix);
        }

        return oldImageUrl ?? string.Empty;
    }

    private async Task<string?> ResolveOptionalBannerImageUrlAsync(string? requestedImageUrl, string? oldImageUrl, string imagePrefix)
    {
        if (string.IsNullOrWhiteSpace(requestedImageUrl))
            return null;

        if (IsDataUrl(requestedImageUrl))
        {
            return await _imageHelper.SaveBase64ImageIfChanged(
                requestedImageUrl,
                oldImageUrl,
                BannerImageSubFolder,
                imagePrefix);
        }

        return oldImageUrl;
    }

    private async Task DeleteReplacedBannerImagesAsync(
        IEnumerable<string?> oldImageUrls,
        IEnumerable<string?> currentImageUrls,
        int bannerId)
    {
        var currentSet = currentImageUrls
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Select(url => url!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidates = oldImageUrls
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Select(url => url!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(url => !currentSet.Contains(url));

        foreach (var oldImageUrl in candidates)
        {
            if (await _unitOfWork.Banners.IsImageUrlUsedByAnotherBannerAsync(oldImageUrl, bannerId))
                continue;

            await _imageHelper.DeleteImageAsync(oldImageUrl);
        }
    }

    private static List<int> NormalizePlacementIds(IEnumerable<int>? placementIds)
    {
        return placementIds?
            .Where(placementId => placementId > 0)
            .Distinct()
            .ToList() ?? new List<int>();
    }

    private static bool ShouldUpdatePlacements(UpdateBannerDto dto)
    {
        return dto.PlacementIds is not null || dto.Placements is { Count: > 0 };
    }

    private static List<int> GetRequestedPlacementIds(UpdateBannerDto dto)
    {
        if (dto.PlacementIds is not null)
            return NormalizePlacementIds(dto.PlacementIds);

        return dto.Placements?
            .Select(placement => placement.Id)
            .Where(placementId => placementId > 0)
            .Distinct()
            .ToList() ?? new List<int>();
    }

    private async Task UpdateBannerPlacementMapsAsync(Banner banner, IEnumerable<int> placementIds)
    {
        var requestedPlacementIds = NormalizePlacementIds(placementIds);
        if (requestedPlacementIds.Count == 0)
            throw new ArgumentException("At least one Placement is required.");

        var placements = await _unitOfWork.BannerPlacements.GetAllByIdsAsync(requestedPlacementIds);
        if (placements.Count != requestedPlacementIds.Count)
            throw new KeyNotFoundException("Some placements not found.");

        var requestedPlacementIdSet = requestedPlacementIds.ToHashSet();
        var existingActivePlacementIdSet = banner.BannerPlacementMaps
            .Where(map => !map.IsDeleted)
            .Select(map => map.PlacementId)
            .ToHashSet();

        var mapsToRemove = banner.BannerPlacementMaps
            .Where(map => !map.IsDeleted && !requestedPlacementIdSet.Contains(map.PlacementId))
            .ToList();

        if (mapsToRemove.Count > 0)
        {
            await _unitOfWork.BannerPlacementMaps.DeleteRangeAsync(mapsToRemove);
        }

        var placementIdsToAdd = requestedPlacementIds
            .Where(placementId => !existingActivePlacementIdSet.Contains(placementId));

        foreach (var placementId in placementIdsToAdd)
        {
            var deletedMap = banner.BannerPlacementMaps
                .FirstOrDefault(map => map.IsDeleted && map.PlacementId == placementId);

            if (deletedMap is not null)
            {
                deletedMap.IsDeleted = false;
                await _unitOfWork.BannerPlacementMaps.UpdateAsync(deletedMap);
                continue;
            }

            var map = new BannerPlacementMap
            {
                BannerId = banner.Id,
                PlacementId = placementId,
            };

            await _unitOfWork.BannerPlacementMaps.AddAsync(map);
        }
    }
}
