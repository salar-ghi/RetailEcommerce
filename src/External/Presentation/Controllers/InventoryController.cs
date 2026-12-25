using Microsoft.AspNetCore.Authorization;
using Presentation.Helpers;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class InventoryController : ControllerBase
{
    private readonly IInventoryService _inventoryService;
    private readonly IHomeCacheService _homeCacheService;

    public InventoryController(
        IInventoryService inventoryService,
        IHomeCacheService homeCacheService)
    {
        _inventoryService = inventoryService;
        _homeCacheService = homeCacheService;
    }

    [AllowAnonymous]
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary()
    {
        return Ok(await _inventoryService.GetSummaryAsync());
    }

    [AllowAnonymous]
    [HttpGet("spaces")]
    public async Task<IActionResult> GetSpaces()
    {
        return Ok(await _inventoryService.GetSpacesAsync());
    }

    [AllowAnonymous]
    [HttpGet("spaces/{id:int}")]
    public async Task<IActionResult> GetSpaceById(int id)
    {
        return Ok(await _inventoryService.GetSpaceByIdAsync(id));
    }

    [HttpPost("spaces")]
    [RequirePermission(PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> CreateSpace(CreateStorageSpaceDto dto)
    {
        var created = await _inventoryService.CreateSpaceAsync(dto);
        return CreatedAtAction(nameof(GetSpaceById), new { id = created.Id }, created);
    }

    [HttpPut("spaces/{id:int}")]
    [RequirePermission(PermissionCatalog.InventoryStorageUpdate, PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> UpdateSpace(int id, CreateStorageSpaceDto dto)
    {
        await _inventoryService.UpdateSpaceAsync(id, dto);
        return NoContent();
    }

    [HttpDelete("spaces/{id:int}")]
    [RequirePermission(PermissionCatalog.InventoryStorageDelete, PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> DeleteSpace(int id)
    {
        await _inventoryService.DeleteSpaceAsync(id);
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("zones")]
    public async Task<IActionResult> GetZones([FromQuery] int? spaceId)
    {
        return Ok(await _inventoryService.GetZonesAsync(spaceId));
    }

    [HttpPost("zones")]
    [RequirePermission(PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> CreateZone(CreateStorageZoneDto dto)
    {
        var created = await _inventoryService.CreateZoneAsync(dto);
        return Ok(created);
    }

    [HttpPut("zones/{id:int}")]
    [RequirePermission(PermissionCatalog.InventoryStorageUpdate, PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> UpdateZone(int id, CreateStorageZoneDto dto)
    {
        await _inventoryService.UpdateZoneAsync(id, dto);
        return NoContent();
    }

    [HttpDelete("zones/{id:int}")]
    [RequirePermission(PermissionCatalog.InventoryStorageDelete, PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> DeleteZone(int id)
    {
        await _inventoryService.DeleteZoneAsync(id);
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("shelves")]
    public async Task<IActionResult> GetShelves([FromQuery] int? spaceId, [FromQuery] int? zoneId)
    {
        return Ok(await _inventoryService.GetShelvesAsync(spaceId, zoneId));
    }

    [HttpPost("shelves")]
    [RequirePermission(PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> CreateShelf(CreateShelfDto dto)
    {
        var created = await _inventoryService.CreateShelfAsync(dto);
        return Ok(created);
    }

    [HttpPut("shelves/{id:int}")]
    [RequirePermission(PermissionCatalog.InventoryStorageUpdate, PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> UpdateShelf(int id, CreateShelfDto dto)
    {
        await _inventoryService.UpdateShelfAsync(id, dto);
        return NoContent();
    }

    [HttpDelete("shelves/{id:int}")]
    [RequirePermission(PermissionCatalog.InventoryStorageDelete, PermissionCatalog.InventoryStorageWrite)]
    public async Task<IActionResult> DeleteShelf(int id)
    {
        await _inventoryService.DeleteShelfAsync(id);
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("stock")]
    public async Task<IActionResult> GetStock(
        [FromQuery] long? productId,
        [FromQuery] int? spaceId,
        [FromQuery] int? zoneId,
        [FromQuery] int? shelfId)
    {
        return Ok(await _inventoryService.GetStockAsync(productId, spaceId, zoneId, shelfId));
    }

    [HttpGet("inputs")]
    [RequirePermission(PermissionCatalog.InventoryInputsRead, PermissionCatalog.InventoryStockRead)]
    public async Task<ActionResult<PagedResultDto<StockInputDto>>> GetInputs(
        [FromQuery] InventoryInputsQueryParams? query = null,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _inventoryService.GetInputsPagedAsync(query ?? new InventoryInputsQueryParams(), cancellationToken));
    }

    [HttpGet("inputs/recent")]
    [RequirePermission(PermissionCatalog.InventoryInputsRead, PermissionCatalog.InventoryStockRead)]
    public async Task<IActionResult> GetRecentInputs([FromQuery] int limit = 10)
    {
        return Ok(await _inventoryService.GetRecentInputsAsync(limit));
    }

    [HttpGet("inputs/expiring")]
    [RequirePermission(PermissionCatalog.InventoryInputsRead, PermissionCatalog.InventoryStockRead)]
    public async Task<IActionResult> GetExpiringInputs([FromQuery] int days = 30)
    {
        return Ok(await _inventoryService.GetExpiringInputsAsync(days));
    }

    [HttpPost("inputs")]
    [RequirePermission(PermissionCatalog.InventoryInputsWrite, PermissionCatalog.InventoryStockWrite)]
    public async Task<IActionResult> RegisterInput(InventoryInputDto dto)
    {
        var created = await _inventoryService.RegisterInputAsync(dto);
        _homeCacheService.Invalidate();
        await _homeCacheService.ClearDistributedAsync();
        return Ok(created);
    }

    [HttpPost("stock/{stockId:long}/reserve")]
    [RequirePermission(PermissionCatalog.InventoryStockUpdate, PermissionCatalog.InventoryStockWrite)]
    public async Task<IActionResult> Reserve(long stockId, [FromQuery] int quantity)
    {
        await _inventoryService.ReserveAsync(stockId, quantity);
        _homeCacheService.Invalidate();
        await _homeCacheService.ClearDistributedAsync();
        return NoContent();
    }

    [HttpPost("stock/{stockId:long}/release-reservation")]
    [RequirePermission(PermissionCatalog.InventoryStockUpdate, PermissionCatalog.InventoryStockWrite)]
    public async Task<IActionResult> ReleaseReservation(long stockId, [FromQuery] int quantity)
    {
        await _inventoryService.ReleaseReservationAsync(stockId, quantity);
        _homeCacheService.Invalidate();
        await _homeCacheService.ClearDistributedAsync();
        return NoContent();
    }
}
