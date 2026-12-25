using Microsoft.AspNetCore.Authorization;
using Presentation.Helpers;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class SupplierController : ControllerBase
{
    private readonly SupplierService _supplierService;
    private readonly ICurrentUserService _currentUserService;
    public SupplierController(SupplierService supplierService, ICurrentUserService currentUserService)
    {
        _supplierService = supplierService;
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
    }

    [Authorize(Roles = "Admin,Manager,Accountant")]
    [HttpGet("suppliers")]
    public async Task<ActionResult<IEnumerable<SupplierDto>>> GetAllSuppliers()
    {
        var suppliers = await _supplierService.GetAllSuppliersAsync();
        return Ok(suppliers);
    }

    [RequirePermission(PermissionCatalog.SuppliersUpdate, PermissionCatalog.SuppliersWrite)]
    [HttpPut("suppliers/{id}/approve")]
    public async Task<ActionResult<SupplierDto>> ApproveSupplier([FromRoute] int id)
    {
        var request = new ApproveSupplierDto
        {
            Id = id,
        };

        var supplier = await _supplierService.ApproveSupplierAsync(request);
        return Ok(supplier);
    }

    [RequirePermission(PermissionCatalog.SuppliersUpdate, PermissionCatalog.SuppliersWrite)]
    [HttpPut("suppliers/{id}/status")]
    public async Task<ActionResult<SupplierDto>> ToggleSupplierStatus([FromRoute] int id, [FromBody] ToggleSupplierStatusDto request)
    {
        if (request is null)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.ValidationFailed,
                Message = "Supplier status payload is required.",
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        var supplier = await _supplierService.ToggleSupplierStatusAsync(id, request.IsApproved);
        return Ok(supplier);
    }

    [Authorize(Roles = "Admin,Manager,Accountant")]
    [HttpGet("suppliers/{id}")]
    public async Task<IActionResult> GetSupplierById(int id)
    {
        var supplier = await _supplierService.GetSupplierByIdAsync(id);
        return Ok(supplier);
    }

    [RequirePermission(PermissionCatalog.SuppliersWrite)]
    [HttpPost("suppliers")]
    public async Task<IActionResult> AddSupplier(SupplierRegistrationDto supplierDto)
    {
        var result = await _supplierService.CreateSupplierAsync(supplierDto);
        if (!result.IsSuccess)
        {
            return BadRequest(result.Error);
        }
        return Ok(result.Value);
    }

    [RequirePermission(PermissionCatalog.SuppliersWrite)]
    [HttpPost("register-new")]
    public async Task<ActionResult<SupplierDto>> RegisterNewSupplier(SupplierRegistrationDto supplierDto)
    {
        var result = await _supplierService.RegisterSupplierAsync(supplierDto);
        if (!result.IsSuccess)
        {
            return BadRequest(result.Error);
        }
        return Ok(new { result.Value });
    }

    [RequirePermission(PermissionCatalog.SuppliersUpdate, PermissionCatalog.SuppliersWrite)]
    [HttpPut("suppliers/{id}")]
    public async Task<IActionResult> UpdateSupplier(int id, UpdateSupplierStatusDto supplierDto)
    {
        if (supplierDto is null)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.ValidationFailed,
                Message = "Supplier update payload is required.",
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        supplierDto.Id = id;
        await _supplierService.UpdateSupplierAsync(supplierDto);
        var supplier = await _supplierService.GetSupplierByIdAsync(id);
        return Ok(supplier);
    }

    [RequirePermission(PermissionCatalog.SuppliersDelete, PermissionCatalog.SuppliersWrite)]
    [HttpDelete("suppliers/{id}")]
    public async Task<IActionResult> DeleteSupplier(int id)
    {
        await _supplierService.DeleteSupplierAsync(id);
        return NoContent();
    }

    [Authorize(Roles = "Admin,Manager,Accountant")]
    [HttpGet("suppliers/search/name")]
    public async Task<IActionResult> SearchSuppliersByName(string name)
    {
        var suppliers = await _supplierService.SearchSuppliersByNameAsync(name);
        return Ok(suppliers);
    }

    [Authorize(Roles = "Admin,Manager,Accountant")]
    [HttpGet("suppliers/search/contact")]
    public async Task<IActionResult> SearchSuppliersByContactInfo(string contactInfo)
    {
        var suppliers = await _supplierService.SearchSuppliersByContactInfoAsync(contactInfo);
        return Ok(suppliers);
    }
}
