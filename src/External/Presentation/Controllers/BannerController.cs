using Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Presentation.Helpers;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class BannerController : ControllerBase
{
    private const string BannerImageSubFolder = "images/banners";
    private const long MaxUploadSizeBytes = 10 * 1024 * 1024;

    private readonly IBannerService _bannerService;
    private readonly IBannerPlacementService _placementService;
    private readonly IImageHelper _imageHelper;
    private readonly IHomeCacheService _homeCacheService;

    public BannerController(
        IBannerService bannerService,
        IBannerPlacementService placementService,
        IImageHelper imageHelper,
        IHomeCacheService homeCacheService)
    {
        _bannerService = bannerService;
        _placementService = placementService;
        _imageHelper = imageHelper;
        _homeCacheService = homeCacheService;
    }

    [AllowAnonymous]
    [HttpGet("placements")]
    public async Task<ActionResult<IEnumerable<BannerPlacementDto>>> GetPlacements()
    {
        return Ok(await _placementService.GetAllAsync());
    }

    [HttpPost("placements")]
    [RequirePermission(PermissionCatalog.MarketingBannersWrite)]
    public async Task<ActionResult<BannerPlacementDto>> CreatePlacement(CreateBannerPlacementDto dto)
    {
        var placement = await _placementService.CreateAsync(dto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetPlacementById), new { id = placement.Id }, placement);
    }

    [AllowAnonymous]
    [HttpGet("placements/{id}")]
    public async Task<ActionResult<BannerPlacementDto>> GetPlacementById(int id)
    {
        var placement = await _placementService.GetByIdAsync(id);
        if (placement == null) return NotFound();
        return Ok(placement);
    }

    [HttpDelete("placements/{id}")]
    [RequirePermission(PermissionCatalog.MarketingBannersDelete, PermissionCatalog.MarketingBannersWrite)]
    public async Task<IActionResult> DeletePlacement(int id)
    {
        await _placementService.DeleteAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet]
    public async Task<ActionResult<IEnumerable<BannerDto>>> GetAll()
    {
        return Ok(await _bannerService.GetAllAsync());
    }

    [AllowAnonymous]
    [HttpGet("{id}")]
    public async Task<ActionResult<BannerDto>> GetById(int id)
    {
        return Ok(await _bannerService.GetByIdAsync(id));
    }

    [AllowAnonymous]
    [HttpGet("active")]
    public async Task<ActionResult<IEnumerable<BannerDto>>> GetActive()
    {
        return Ok(await _bannerService.GetActiveAsync());
    }

    [AllowAnonymous]
    [HttpGet("placement/{placementKey}")]
    public async Task<ActionResult<IEnumerable<BannerDto>>> GetByPlacement(string placementKey)
    {
        if (!Enum.TryParse<BannerPageCode>(
            placementKey,
            ignoreCase: true,
            out var placementCode))
        {
            return BadRequest($"Invalid placement key: {placementKey}");
        }

        return Ok(await _bannerService.GetByPlacementAsync(placementCode));
    }

    [HttpPost("banner")]
    [RequirePermission(PermissionCatalog.MarketingBannersWrite)]
    public async Task<ActionResult<int>> Create(CreateBannerDto dto)
    {
        var id = await _bannerService.CreateAsync(dto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetById), new { id }, id);
    }

    [HttpPost("banner/upload")]
    [RequirePermission(PermissionCatalog.MarketingBannersWrite)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes * 2)]
    public async Task<ActionResult<int>> CreateWithUpload(
        [FromForm] BannerMultipartRequest request,
        CancellationToken cancellationToken = default)
    {
        var desktopUrl = request.ImageUrl ?? string.Empty;
        if (request.Image is { Length: > 0 })
        {
            var saved = await _imageHelper.SaveUploadedImageAsync(
                request.Image,
                BannerImageSubFolder,
                "banner-desktop",
                new ImageSaveOptions(MaxWidth: 1400, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f),
                cancellationToken);
            desktopUrl = saved.Url;
        }

        var mobileUrl = request.MobileImageUrl;
        if (request.MobileImage is { Length: > 0 })
        {
            var savedMobile = await _imageHelper.SaveUploadedImageAsync(
                request.MobileImage,
                BannerImageSubFolder,
                "banner-mobile",
                new ImageSaveOptions(MaxWidth: 800, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f),
                cancellationToken);
            mobileUrl = savedMobile.Url;
        }

        var dto = new CreateBannerDto
        {
            Name = request.Name,
            Description = request.Description,
            AltText = request.AltText,
            ImageUrl = desktopUrl,
            MobileImageUrl = mobileUrl,
            Link = request.Link,
            CallToActionText = request.CallToActionText,
            Type = request.Type,
            Size = request.Size,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            IsActive = request.IsActive,
            Priority = request.Priority,
            PlacementIds = request.PlacementIds
        };

        var id = await _bannerService.CreateAsync(dto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetById), new { id }, id);
    }

    [HttpPatch("{id}/status")]
    [RequirePermission(PermissionCatalog.MarketingBannersUpdate, PermissionCatalog.MarketingBannersWrite)]
    public async Task<ActionResult<BannerDto>> UpdateStatus(int id, [FromBody] UpdateBannerStatusDto dto)
    {
        if (id == 0) return BadRequest();

        var banner = await _bannerService.UpdateStatusAsync(id, dto.IsActive);
        _homeCacheService.Invalidate();
        return Ok(banner);
    }

    [HttpPut("{id}")]
    [RequirePermission(PermissionCatalog.MarketingBannersUpdate, PermissionCatalog.MarketingBannersWrite)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateBannerDto dto)
    {
        if (id <= 0) return BadRequest();
        dto.Id = id;
        await _bannerService.UpdateAsync(dto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpPut("{id}/upload")]
    [RequirePermission(PermissionCatalog.MarketingBannersUpdate, PermissionCatalog.MarketingBannersWrite)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes * 2)]
    public async Task<IActionResult> UpdateWithUpload(
        int id,
        [FromForm] BannerMultipartRequest request,
        CancellationToken cancellationToken = default)
    {
        if (id <= 0) return BadRequest();

        var desktopUrl = request.ImageUrl ?? string.Empty;
        if (request.Image is { Length: > 0 })
        {
            var saved = await _imageHelper.SaveUploadedImageAsync(
                request.Image,
                BannerImageSubFolder,
                "banner-desktop",
                new ImageSaveOptions(MaxWidth: 1400, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f),
                cancellationToken);
            desktopUrl = saved.Url;
        }

        var mobileUrl = request.MobileImageUrl;
        if (request.MobileImage is { Length: > 0 })
        {
            var savedMobile = await _imageHelper.SaveUploadedImageAsync(
                request.MobileImage,
                BannerImageSubFolder,
                "banner-mobile",
                new ImageSaveOptions(MaxWidth: 800, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400, Quality: 78f),
                cancellationToken);
            mobileUrl = savedMobile.Url;
        }

        var dto = new UpdateBannerDto
        {
            Id = id,
            Name = request.Name,
            Description = request.Description,
            AltText = request.AltText,
            ImageUrl = desktopUrl,
            MobileImageUrl = mobileUrl,
            Link = request.Link,
            CallToActionText = request.CallToActionText,
            Type = request.Type,
            Size = request.Size,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            IsActive = request.IsActive,
            Priority = request.Priority,
            PlacementIds = request.PlacementIds
        };

        await _bannerService.UpdateAsync(dto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("{id}")]
    [RequirePermission(PermissionCatalog.MarketingBannersDelete, PermissionCatalog.MarketingBannersWrite)]
    public async Task<IActionResult> Delete(int id)
    {
        await _bannerService.DeleteAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }
}

public sealed class BannerMultipartRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? AltText { get; set; }
    public string? ImageUrl { get; set; }
    public string? MobileImageUrl { get; set; }
    public IFormFile? Image { get; set; }
    public IFormFile? MobileImage { get; set; }
    public string? Link { get; set; }
    public string? CallToActionText { get; set; }
    public BannerType Type { get; set; }
    public BannerSize Size { get; set; }
    public DateTime? StartDate { get; set; }
    public DateTime? EndDate { get; set; }
    public bool IsActive { get; set; } = true;
    public int Priority { get; set; }
    public List<int>? PlacementIds { get; set; }
}
