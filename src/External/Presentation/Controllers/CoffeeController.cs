namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class CoffeeController : ControllerBase
{
    private readonly CategoryService _categoryService;

    public CoffeeController(CategoryService categoryService)
    {
        _categoryService = categoryService;
    }

    [HttpGet("Index")]
    public async Task<ActionResult<CategoryPageDataDto>> Index(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 24,
        [FromQuery] string? search = null,
        [FromQuery] string? sort = null)
    {
        var result = await _categoryService.GetCategoryPageDataAsync("coffee", page, pageSize, search, sort);
        return Ok(result);
    }
}
