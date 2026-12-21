using Microsoft.AspNetCore.Authorization;
using Presentation.Helpers;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class TagController : ControllerBase
{
    private readonly TagService _tagService;

    public TagController(TagService tagService)
    {
        _tagService = tagService;
    }

    // Tag CRUD Operations
    [AllowAnonymous]
    [HttpGet("tags")]
    public async Task<IActionResult> GetAllTags()
    {
        var tags = await _tagService.GetAllTagsAsync();
        return Ok(tags);
    }

    [AllowAnonymous]
    [HttpGet("tags/{id:int}")]
    public async Task<IActionResult> GetTagById(int id)
    {
        var tag = await _tagService.GetTagByIdAsync(id);
        return Ok(tag);
    }

    [HttpPost("tags")]
    [RequirePermission(PermissionCatalog.CatalogTagsWrite)]
    public async Task<IActionResult> AddTag([FromBody] CreateTagDto tagDto)
    {
        var createdTag = await _tagService.AddTagAsync(tagDto);
        return CreatedAtAction(nameof(GetTagById), new { id = createdTag.Id }, createdTag);
    }

    [HttpPut("tags/{id:int}")]
    [RequirePermission(PermissionCatalog.CatalogTagsUpdate, PermissionCatalog.CatalogTagsWrite)]
    public async Task<IActionResult> UpdateTag(int id, [FromBody] UpdateTagDto tagDto)
    {
        var updatedTag = await _tagService.UpdateTagAsync(id, tagDto);
        return Ok(updatedTag);
    }

    [HttpDelete("tags/{id:int}")]
    [RequirePermission(PermissionCatalog.CatalogTagsDelete, PermissionCatalog.CatalogTagsWrite)]
    public async Task<IActionResult> DeleteTag(int id)
    {
        await _tagService.DeleteTagAsync(id);
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("tags/search/name")]
    public async Task<IActionResult> SearchTagsByName([FromQuery] string name)
    {
        var tags = await _tagService.SearchTagsByNameAsync(name);
        return Ok(tags);
    }
}
