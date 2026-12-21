using Microsoft.AspNetCore.Authorization;
using Presentation.Helpers;

namespace Presentation.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class BrandController : ControllerBase
{
    private const string BrandImageSubFolder = "images/brands";
    private const long MaxUploadSizeBytes = 10 * 1024 * 1024;

    private readonly BrandService _brandService;
    private readonly IImageHelper _imageHelper;
    private readonly IHomeCacheService _homeCacheService;

    public BrandController(
        BrandService brandService,
        IImageHelper imageHelper,
        IHomeCacheService homeCacheService)
    {
        _brandService = brandService;
        _imageHelper = imageHelper;
        _homeCacheService = homeCacheService;
    }

    [AllowAnonymous]
    [HttpGet("brands")]
    public async Task<IActionResult> GetAllBrands()
    {
        var brands = await _brandService.GetAllBrandsAsync();
        return Ok(brands);
    }

    [AllowAnonymous]
    [HttpGet("brands/{id}")]
    public async Task<IActionResult> GetBrandById(int id)
    {
        var brand = await _brandService.GetBrandByIdAsync(id);
        return Ok(brand);
    }

    [HttpPost("brands")]
    [RequirePermission(PermissionCatalog.CatalogBrandsWrite)]
    public async Task<IActionResult> AddBrand(BrandDto brandDto)
    {
        await _brandService.AddBrandAsync(brandDto);
        _homeCacheService.Invalidate();
        return Ok("brand created successflly");
    }

    [HttpPost("brands/upload")]
    [RequirePermission(PermissionCatalog.CatalogBrandsWrite)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> AddBrandWithUpload(
        [FromForm] BrandMultipartRequest request,
        CancellationToken cancellationToken = default)
    {
        var logoUrl = request.Logo;
        if (request.LogoFile is { Length: > 0 })
        {
            var saved = await _imageHelper.SaveUploadedImageAsync(
                request.LogoFile,
                BrandImageSubFolder,
                "brand",
                new ImageSaveOptions(MaxWidth: 600, MaxHeight: 600, GenerateThumbnail: true, ThumbnailMaxSize: 400),
                cancellationToken);
            logoUrl = saved.Url;
        }

        await _brandService.AddBrandAsync(new BrandDto
        {
            Name = request.Name,
            Description = request.Description ?? string.Empty,
            Logo = logoUrl,
            CategoryIds = request.CategoryIds ?? new List<int>()
        });

        _homeCacheService.Invalidate();
        return Ok("brand created successflly");
    }

    [HttpPut("brands/{id}")]
    [RequirePermission(PermissionCatalog.CatalogBrandsUpdate, PermissionCatalog.CatalogBrandsWrite)]
    public async Task<IActionResult> UpdateBrand(int? id, BrandUpdateDto brandDto)
    {
        if (id == null || id is 0) return BadRequest();
        brandDto.Id = id.Value;
        var updatedBrand = await _brandService.UpdateBrandAsync(brandDto);
        _homeCacheService.Invalidate();
        return Ok(updatedBrand);
    }

    [HttpPut("brands/{id}/upload")]
    [RequirePermission(PermissionCatalog.CatalogBrandsUpdate, PermissionCatalog.CatalogBrandsWrite)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> UpdateBrandWithUpload(
        int? id,
        [FromForm] BrandMultipartRequest request,
        CancellationToken cancellationToken = default)
    {
        if (id == null || id is 0) return BadRequest();

        var logoUrl = request.Logo;
        if (request.LogoFile is { Length: > 0 })
        {
            var saved = await _imageHelper.SaveUploadedImageAsync(
                request.LogoFile,
                BrandImageSubFolder,
                "brand",
                new ImageSaveOptions(MaxWidth: 600, MaxHeight: 600, GenerateThumbnail: true, ThumbnailMaxSize: 400),
                cancellationToken);
            logoUrl = saved.Url;
        }

        var updatedBrand = await _brandService.UpdateBrandAsync(new BrandUpdateDto
        {
            Id = id.Value,
            Name = request.Name,
            Description = request.Description ?? string.Empty,
            Logo = logoUrl,
            CategoryIds = request.CategoryIds
        });

        _homeCacheService.Invalidate();
        return Ok(updatedBrand);
    }

    [HttpDelete("brands/{id}")]
    [RequirePermission(PermissionCatalog.CatalogBrandsDelete, PermissionCatalog.CatalogBrandsWrite)]
    public async Task<IActionResult> DeleteBrand(int id)
    {
        await _brandService.DeleteBrandAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("brands/search/name")]
    public async Task<IActionResult> SearchBrandsByName(string name)
    {
        var brands = await _brandService.SearchBrandsByNameAsync(name);
        return Ok(brands);
    }

    [AllowAnonymous]
    [HttpGet("brands/search/description")]
    public async Task<IActionResult> SearchBrandsByDescription(string description)
    {
        var brands = await _brandService.SearchBrandsByDescriptionAsync(description);
        return Ok(brands);
    }
}

public sealed class BrandMultipartRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Logo { get; set; }
    public IFormFile? LogoFile { get; set; }
    public List<int>? CategoryIds { get; set; }
}
