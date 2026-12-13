using Presentation.Helpers;
using Presentation.Services;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class CategoryController : ControllerBase
{
    private const string CategoryImageSubFolder = "images/categories";
    private const long MaxUploadSizeBytes = 10 * 1024 * 1024;

    private readonly CategoryService _categoryService;
    private readonly CategoryAttributeService _categoryAttributeService;
    private readonly IImageHelper _imageHelper;
    private readonly IHomeCacheService _homeCacheService;

    public CategoryController(
        CategoryService categoryService,
        CategoryAttributeService categoryAttributeService,
        IImageHelper imageHelper,
        IHomeCacheService homeCacheService)
    {
        _categoryService = categoryService;
        _categoryAttributeService = categoryAttributeService;
        _imageHelper = imageHelper;
        _homeCacheService = homeCacheService;
    }

    [HttpGet("/api/{categorySlug}/Index", Order = 100)]
    [HttpGet("{categorySlug}/Index")]
    public async Task<ActionResult<CategoryPageDataDto>> GetCategoryIndex(
        string categorySlug,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 24,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null)
    {
        var result = await _categoryService.GetCategoryPageDataAsync(categorySlug, page, pageSize, search, sort);
        return Ok(result);
    }

    [HttpGet("categories")]
    public async Task<IActionResult> GetAllCategories()
    {
        var categories = await _categoryService.GetAllCategoriesWithDetailsAsync();
        return Ok(categories);
    }

    [HttpGet("categories/{id}")]
    public async Task<IActionResult> GetCategoryById(int id)
    {
        var category = await _categoryService.GetCategoryByIdAsync(id);
        return Ok(category);
    }

    [HttpPost("categories")]
    public async Task<IActionResult> AddCategory(CategoryDto categoryDto)
    {
        await _categoryService.AddCategoryAsync(categoryDto);
        _homeCacheService.Invalidate();
        return Ok("category created successflly");
    }

    [HttpPost("categories/upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> AddCategoryWithUpload(
        [FromForm] CategoryMultipartRequest request,
        CancellationToken cancellationToken = default)
    {
        var imageUrl = request.Image ?? string.Empty;
        if (request.ImageFile is { Length: > 0 })
        {
            var saved = await _imageHelper.SaveUploadedImageAsync(
                request.ImageFile,
                CategoryImageSubFolder,
                "category",
                new ImageSaveOptions(MaxWidth: 600, MaxHeight: 600, GenerateThumbnail: true, ThumbnailMaxSize: 400),
                cancellationToken);
            imageUrl = saved.Url;
        }

        await _categoryService.AddCategoryAsync(new CategoryDto
        {
            Name = request.Name,
            Description = request.Description ?? string.Empty,
            ParentId = request.ParentId,
            Image = imageUrl
        });

        _homeCacheService.Invalidate();
        return Ok("category created successflly");
    }

    [HttpPut("categories/{id}")]
    public async Task<IActionResult> UpdateCategory(int? id, CategoryDto categoryDto)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);
        if (id == null || id is 0) return BadRequest();

        categoryDto.Id = id.Value;
        await _categoryService.UpdateCategoryAsync(categoryDto);
        _homeCacheService.Invalidate();

        return NoContent();
    }

    [HttpPut("categories/{id}/upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> UpdateCategoryWithUpload(
        int? id,
        [FromForm] CategoryMultipartRequest request,
        CancellationToken cancellationToken = default)
    {
        if (id == null || id is 0) return BadRequest();

        var imageUrl = request.Image ?? string.Empty;
        if (request.ImageFile is { Length: > 0 })
        {
            var saved = await _imageHelper.SaveUploadedImageAsync(
                request.ImageFile,
                CategoryImageSubFolder,
                "category",
                new ImageSaveOptions(MaxWidth: 600, MaxHeight: 600, GenerateThumbnail: true, ThumbnailMaxSize: 400),
                cancellationToken);
            imageUrl = saved.Url;
        }

        await _categoryService.UpdateCategoryAsync(new CategoryDto
        {
            Id = id.Value,
            Name = request.Name,
            Description = request.Description ?? string.Empty,
            ParentId = request.ParentId,
            Image = imageUrl
        });

        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("categories/{id}")]
    public async Task<IActionResult> DeleteCategory(int id)
    {
        await _categoryService.DeleteCategoryAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpGet("categories/search/name")]
    public async Task<IActionResult> SearchCategoriesByName(string name)
    {
        var categories = await _categoryService.SearchCategoriesByNameAsync(name);
        return Ok(categories);
    }

    [HttpGet("categories/search/description")]
    public async Task<IActionResult> SearchCategoriesByDescription(string description)
    {
        var categories = await _categoryService.SearchCategoriesByDescriptionAsync(description);
        return Ok(categories);
    }

    [HttpGet("categories/{categoryId:int}/attributes")]
    public async Task<IActionResult> GetCategoryAttributeDefinitions(int categoryId)
    {
        var attributes = await _categoryAttributeService.GetCategoryAttributeDefinitionsAsync(categoryId);
        return Ok(attributes);
    }

    [HttpPost("categories/{categoryId:int}/attributes")]
    public async Task<IActionResult> AssignCategoryAttribute(int categoryId, AssignCategoryAttributeDefinitionDto request)
    {
        var categoryAttribute = await _categoryAttributeService.AssignCategoryAttributeDefinitionAsync(categoryId, request);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetCategoryAttributeDefinitions), new { categoryId }, categoryAttribute);
    }

    [HttpPut("categories/{categoryId:int}/attributes/{id:int}")]
    public async Task<IActionResult> UpdateCategoryAttributeDefinition(int categoryId, int id, UpdateCategoryAttributeDefinitionDto request)
    {
        var categoryAttribute = await _categoryAttributeService.UpdateCategoryAttributeDefinitionAsync(categoryId, id, request);
        _homeCacheService.Invalidate();
        return Ok(categoryAttribute);
    }

    [HttpDelete("categories/{categoryId:int}/attributes/{id:int}")]
    public async Task<IActionResult> RemoveCategoryAttributeDefinition(int categoryId, int id)
    {
        await _categoryAttributeService.RemoveCategoryAttributeDefinitionAsync(categoryId, id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [Authorize]
    [HttpPost("categories/{categoryId:int}/attributes/bulk-sync")]
    public async Task<IActionResult> BulkSyncCategoryAttributes(
        int categoryId,
        [FromBody] BulkSyncCategoryAttributesRequestDto? request,
        [FromServices] IUserService userService,
        [FromServices] ICurrentUserService? currentUserService = null,
        CancellationToken cancellationToken = default)
    {
        var denied = await PermissionAuthorizationHelper.RequirePermissionAsync(
            this,
            userService,
            currentUserService,
            PermissionCatalog.CatalogCategoriesWrite);
        if (denied != null)
            return denied;

        if (request == null)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = "بدنه درخواست همگام‌سازی ویژگی‌ها الزامی است.",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }

        try
        {
            var resolved = await _categoryAttributeService.BulkSyncCategoryAttributesAsync(
                categoryId,
                request,
                cancellationToken);
            _homeCacheService.Invalidate();
            return Ok(resolved);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status404NotFound,
                ErrorCode = ErrorCodes.NotFound,
                Message = ex.Message,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = ex.Message,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }
    }

    [HttpGet("category-attributes")]
    public async Task<IActionResult> GetAllCategoryAttributes()
    {
        var attributes = await _categoryAttributeService.GetAllAttributesAsync();
        return Ok(attributes);
    }

    [HttpGet("category-attributes/{id}")]
    public async Task<IActionResult> GetCategoryAttributeById(int id)
    {
        var attribute = await _categoryAttributeService.GetAttributeByIdAsync(id);
        return Ok(attribute);
    }

    [HttpPost("category-attributes")]
    public async Task<IActionResult> AddCategoryAttribute(CategoryAttributeDto attributeDto)
    {
        var createdAttribute = await _categoryAttributeService.AddAttributeAsync(attributeDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetCategoryAttributeById), new { id = createdAttribute.Id }, createdAttribute);
    }

    [HttpPut("category-attributes/{id}")]
    public async Task<IActionResult> UpdateCategoryAttribute(int id, CategoryAttributeDto attributeDto)
    {
        if (id != attributeDto.Id) return BadRequest();
        await _categoryAttributeService.UpdateAttributeAsync(attributeDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("category-attributes/{id}")]
    public async Task<IActionResult> DeleteCategoryAttribute(int id)
    {
        await _categoryAttributeService.DeleteAttributeAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpGet("category-attributes/search/category")]
    public async Task<IActionResult> SearchCategoryAttributesByCategoryId(int categoryId)
    {
        var attributes = await _categoryAttributeService.SearchAttributesByCategoryIdAsync(categoryId);
        return Ok(attributes);
    }

    [HttpGet("category-attributes/search/key")]
    public async Task<IActionResult> SearchCategoryAttributesByKey(string key)
    {
        var attributes = await _categoryAttributeService.SearchAttributesByKeyAsync(key);
        return Ok(attributes);
    }
}

public sealed class CategoryMultipartRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int? ParentId { get; set; }
    public string? Image { get; set; }
    public IFormFile? ImageFile { get; set; }
}
