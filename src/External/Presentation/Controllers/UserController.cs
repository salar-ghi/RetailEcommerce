using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class UserController : ControllerBase
{
    private readonly ICurrentUserService _currentUserService;
    private readonly IUserService _userService;
    private readonly RoleService _roleService;
    private readonly UserRoleService _userRoleService;
    private readonly UserAddressService _addressService;

    public UserController(ICurrentUserService currentUserService,
        IUserService userService,
        RoleService roleService,
        UserRoleService userRoleService,
        UserAddressService addressService)
    {
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        _userService = userService;
        _roleService = roleService;
        _userRoleService = userRoleService;
        _addressService = addressService;
    }

    // Self-service profile endpoints (authenticated user only; no users.users.* admin permission required)
    [HttpGet("profile")]
    public async Task<IActionResult> GetProfile()
    {
        var actorId = ResolveActorId();
        if (string.IsNullOrWhiteSpace(actorId))
            return UnauthorizedError("Authentication is required.");

        try
        {
            var profile = await _userService.GetProfileAsync(actorId);
            return Ok(profile);
        }
        catch (KeyNotFoundException ex)
        {
            return UnauthorizedError(ex.Message);
        }
    }

    [HttpPut("profile")]
    public async Task<IActionResult> UpdateProfile([FromBody] UpdateUserProfileDto? profileDto)
    {
        var actorId = ResolveActorId();
        if (string.IsNullOrWhiteSpace(actorId))
            return UnauthorizedError("Authentication is required.");

        if (profileDto == null)
            return BadRequestError("Profile payload is required.");

        try
        {
            var updated = await _userService.UpdateProfileAsync(actorId, profileDto);
            return Ok(updated);
        }
        catch (UnauthorizedAccessException ex)
        {
            return ForbiddenError(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BadRequestError(ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            return UnauthorizedError(ex.Message);
        }
    }

    // User CRUD Operations
    [HttpGet("users")]
    public async Task<IActionResult> GetAllUsers(
        [FromQuery] UserQueryParams? query = null,
        CancellationToken cancellationToken = default)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.UsersRead);
        if (denied != null) return denied;

        if (query is { HasQueryParameters: true })
        {
            var pagedUsers = await _userService.GetUsersPagedAsync(query, cancellationToken);
            return Ok(pagedUsers);
        }

        var users = await _userService.GetAllUsersAsync();
        return Ok(users);
    }

    [HttpGet("users/{id}")]
    public async Task<IActionResult> GetUserById(string id)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.UsersRead);
        if (denied != null) return denied;

        var user = await _userService.GetUserByIdAsync(id);
        return Ok(user);
    }

    [HttpPost("users")]
    public async Task<IActionResult> AddUser([FromBody] AddUserDto userDto)
    {
        var (denied, actorPermissions) = await RequirePermissionAsync(PermissionCatalog.UsersWrite);
        if (denied != null) return denied;

        if (userDto == null)
            return BadRequestError("User payload is required.");

        var requestedPermissions = (!userDto.HasExplicitPermissions && userDto.DirectPermissions != null)
            ? userDto.DirectPermissions
            : userDto.Permissions;

        if (!PermissionCatalog.TryValidateAndNormalize(requestedPermissions, out var normalizedDirect, out var permError))
            return BadRequestError(permError!);

        if (userDto.IsAdmin && normalizedDirect.Count == 0)
            return BadRequestError("An administrator account requires at least one explicit permission grant.");

        var directExcess = EnsureCanDelegate(normalizedDirect, actorPermissions);
        if (directExcess != null) return directExcess;

        if (userDto.RoleIds is { Count: > 0 })
        {
            var rolePermissions = await _userService.GetRolePermissionsUnionAsync(userDto.RoleIds);
            var roleExcess = EnsureCanDelegate(rolePermissions, actorPermissions);
            if (roleExcess != null) return roleExcess;
        }

        var result = await _userService.AddUserAsync(userDto);

        if (!result.IsSuccess)
            return BadRequestError(result.Error);

        var createdUser = await _userService.GetUserByIdAsync(result.Value);
        return Ok(ApiResponse<object>.Ok(
            new
            {
                UserId = createdUser.Id,
                createdUser.Id,
                createdUser.FirstName,
                createdUser.LastName,
                createdUser.Username,
                createdUser.Email,
                createdUser.PhoneNumber,
                createdUser.IsAdmin,
                createdUser.Roles,
                createdUser.RoleIds,
                createdUser.Permissions,
                createdUser.DirectPermissions,
                User = createdUser
            },
            "User added successfully",
            HttpContext?.TraceIdentifier ?? string.Empty));
    }

    [HttpPut("users/{id}")]
    public async Task<IActionResult> UpdateUser(string id, [FromBody] UserDto userDto)
    {
        var (denied, actorPermissions) = await RequirePermissionAsync(PermissionCatalog.UsersUpdate);
        if (denied != null) return denied;

        if (userDto == null)
            return BadRequestError("User payload is required.");

        if (string.IsNullOrEmpty(userDto.Id))
            userDto.Id = id;
        else if (!string.Equals(id, userDto.Id, StringComparison.Ordinal))
            return BadRequestError("Route user ID does not match payload ID.");

        var requestedDirect = userDto.DirectPermissions ?? (userDto.HasExplicitPermissions ? userDto.Permissions : null);
        List<string>? normalizedDirect = null;
        if (requestedDirect != null)
        {
            if (!PermissionCatalog.TryValidateAndNormalize(requestedDirect, out normalizedDirect, out var permError))
                return BadRequestError(permError!);

            var directExcess = EnsureCanDelegate(normalizedDirect, actorPermissions);
            if (directExcess != null) return directExcess;
        }

        IReadOnlyList<string> rolePermissions = Array.Empty<string>();
        if (userDto.RoleIds is { Count: > 0 })
        {
            rolePermissions = await _userService.GetRolePermissionsUnionAsync(userDto.RoleIds);
            var roleExcess = EnsureCanDelegate(rolePermissions, actorPermissions);
            if (roleExcess != null) return roleExcess;
        }

        if (userDto.IsAdmin && requestedDirect != null && normalizedDirect!.Count == 0 && rolePermissions.Count == 0)
            return BadRequestError("An administrator account requires at least one explicit permission grant.");

        try
        {
            var updated = await _userService.UpdateUserAsync(userDto);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequestError(ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFoundError(ex.Message);
        }
    }

    [HttpPut("users/{id}/permissions")]
    public async Task<IActionResult> UpdateUserPermissions(string id, [FromBody] List<string>? permissions)
    {
        var (denied, actorPermissions) = await RequirePermissionAsync(PermissionCatalog.UsersUpdate);
        if (denied != null) return denied;

        if (!PermissionCatalog.TryValidateAndNormalize(permissions, out var normalized, out var permError))
            return BadRequestError(permError!);

        var excess = EnsureCanDelegate(normalized, actorPermissions);
        if (excess != null) return excess;

        try
        {
            var updated = await _userService.UpdateUserPermissionsAsync(id, normalized);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequestError(ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFoundError(ex.Message);
        }
    }

    [HttpDelete("users/{id}")]
    public async Task<IActionResult> DeleteUser(string id)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.UsersDelete);
        if (denied != null) return denied;

        await _userService.DeleteUserAsync(id);
        return NoContent();
    }

    [HttpGet("users/search/username")]
    public async Task<IActionResult> SearchUsersByUsername(string username)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.UsersRead);
        if (denied != null) return denied;

        var users = await _userService.SearchUsersByUsernameAsync(username);
        return Ok(users);
    }

    [HttpGet("users/search/email")]
    public async Task<IActionResult> SearchUsersByEmail(string email)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.UsersRead);
        if (denied != null) return denied;

        var users = await _userService.SearchUsersByEmailAsync(email);
        return Ok(users);
    }

    // Role CRUD Operations
    [HttpGet("roles")]
    public async Task<IActionResult> GetAllRoles()
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesRead);
        if (denied != null) return denied;

        var roles = await _roleService.GetAllRolesAsync();
        return Ok(roles);
    }

    [HttpGet("roles/{id}")]
    public async Task<IActionResult> GetRoleById(int id)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesRead);
        if (denied != null) return denied;

        var role = await _roleService.GetRoleByIdAsync(id);
        return Ok(role);
    }

    [HttpPost("roles")]
    public async Task<IActionResult> AddRole([FromBody] RoleDto roleDto)
    {
        var (denied, actorPermissions) = await RequirePermissionAsync(PermissionCatalog.RolesWrite);
        if (denied != null) return denied;

        if (roleDto == null || string.IsNullOrWhiteSpace(roleDto.Name))
            return BadRequestError("Role name is required.");

        if (!PermissionCatalog.TryValidateAndNormalize(roleDto.Permissions, out var normalized, out var permError))
            return BadRequestError(permError!);

        var excess = EnsureCanDelegate(normalized, actorPermissions);
        if (excess != null) return excess;

        var created = await _roleService.AddRoleAsync(roleDto);
        return CreatedAtAction(nameof(GetRoleById), new { id = created.Id }, created);
    }

    [HttpPut("roles/{id}")]
    public async Task<IActionResult> UpdateRole(int id, [FromBody] RoleDto roleDto)
    {
        var (denied, actorPermissions) = await RequirePermissionAsync(PermissionCatalog.RolesUpdate);
        if (denied != null) return denied;

        if (roleDto == null || string.IsNullOrWhiteSpace(roleDto.Name))
            return BadRequestError("Role name is required.");

        if (roleDto.Id == 0)
            roleDto.Id = id;
        else if (id != roleDto.Id)
            return BadRequestError("Route role ID does not match payload ID.");

        if (!PermissionCatalog.TryValidateAndNormalize(roleDto.Permissions, out var normalized, out var permError))
            return BadRequestError(permError!);

        var excess = EnsureCanDelegate(normalized, actorPermissions);
        if (excess != null) return excess;

        try
        {
            var updatedRole = await _roleService.UpdateRoleAsync(roleDto);
            return Ok(updatedRole);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFoundError(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BadRequestError(ex.Message);
        }
    }

    [HttpDelete("roles/{id}")]
    public async Task<IActionResult> DeleteRole(int id)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesDelete);
        if (denied != null) return denied;

        await _roleService.DeleteRoleAsync(id);
        return NoContent();
    }

    [HttpGet("roles/search/name")]
    public async Task<IActionResult> SearchRolesByName(string name)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesRead);
        if (denied != null) return denied;

        var roles = await _roleService.SearchRolesByNameAsync(name);
        return Ok(roles);
    }

    // UserRole CRUD Operations
    [HttpGet("user-roles")]
    public async Task<IActionResult> GetAllUserRoles()
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesRead);
        if (denied != null) return denied;

        var userRoles = await _userRoleService.GetAllUserRolesAsync();
        return Ok(userRoles);
    }

    [HttpGet("user-roles/{userId}/{roleId}")]
    public async Task<IActionResult> GetUserRoleById(string userId, int roleId)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesRead);
        if (denied != null) return denied;

        var userRole = await _userRoleService.GetUserRoleByIdAsync(userId, roleId);
        return Ok(userRole);
    }

    [HttpPost("user-roles")]
    public async Task<IActionResult> AddUserRole(UserRoleDto userRoleDto)
    {
        var (denied, actorPermissions) = await RequirePermissionAsync(PermissionCatalog.RolesUpdate);
        if (denied != null) return denied;

        var rolePermissions = await _userService.GetRolePermissionsUnionAsync(new[] { userRoleDto.RoleId });
        var excess = EnsureCanDelegate(rolePermissions, actorPermissions);
        if (excess != null) return excess;

        await _userRoleService.AddUserRoleAsync(userRoleDto);
        return CreatedAtAction(nameof(GetUserRoleById), new { userId = userRoleDto.UserId, roleId = userRoleDto.RoleId }, userRoleDto);
    }

    [HttpPut("user-roles/{userId}/{roleId}")]
    public async Task<IActionResult> UpdateUserRole(string userId, int roleId, UserRoleDto userRoleDto)
    {
        var (denied, actorPermissions) = await RequirePermissionAsync(PermissionCatalog.RolesUpdate);
        if (denied != null) return denied;

        if (userId != userRoleDto.UserId || roleId != userRoleDto.RoleId) return BadRequest();

        var rolePermissions = await _userService.GetRolePermissionsUnionAsync(new[] { userRoleDto.RoleId });
        var excess = EnsureCanDelegate(rolePermissions, actorPermissions);
        if (excess != null) return excess;

        await _userRoleService.UpdateUserRoleAsync(userRoleDto);
        return NoContent();
    }

    [HttpDelete("user-roles/{userId}/{roleId}")]
    public async Task<IActionResult> DeleteUserRole(string userId, int roleId)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesUpdate);
        if (denied != null) return denied;

        await _userRoleService.DeleteUserRoleAsync(userId, roleId);
        return NoContent();
    }

    [HttpGet("user-roles/search/user")]
    public async Task<IActionResult> SearchUserRolesByUserId(string userId)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesRead);
        if (denied != null) return denied;

        var userRoles = await _userRoleService.SearchUserRolesByUserIdAsync(userId);
        return Ok(userRoles);
    }

    [HttpGet("user-roles/search/role")]
    public async Task<IActionResult> SearchUserRolesByRoleId(int roleId)
    {
        var (denied, _) = await RequirePermissionAsync(PermissionCatalog.RolesRead);
        if (denied != null) return denied;

        var userRoles = await _userRoleService.SearchUserRolesByRoleIdAsync(roleId);
        return Ok(userRoles);
    }

    // UserAddress CRUD Operations
    [HttpGet("addresses")]
    public async Task<IActionResult> GetAllAddresses()
    {
        var addresses = await _addressService.GetAllAddressesAsync();
        return Ok(addresses);
    }

    [HttpGet("addresses/{id}")]
    public async Task<IActionResult> GetAddressById(int id)
    {
        var address = await _addressService.GetAddressByIdAsync(id);
        return Ok(address);
    }

    [HttpPost("addresses")]
    public async Task<IActionResult> AddAddress(UserAddressDto addressDto)
    {
        var created = await _addressService.AddAddressAsync(addressDto);
        return CreatedAtAction(nameof(GetAddressById), new { id = created.Id }, created);
    }

    [HttpPut("addresses/{id}")]
    public async Task<IActionResult> UpdateAddress(int id, UserAddressDto addressDto)
    {
        if (id != addressDto.Id) return BadRequest();
        await _addressService.UpdateAddressAsync(addressDto);
        return NoContent();
    }

    [HttpDelete("addresses/{id}")]
    public async Task<IActionResult> DeleteAddress(int id)
    {
        await _addressService.DeleteAddressAsync(id);
        return NoContent();
    }

    [HttpGet("addresses/search/user")]
    public async Task<IActionResult> SearchAddressesByUserId(string userId)
    {
        var addresses = await _addressService.SearchAddressesByUserIdAsync(userId);
        return Ok(addresses);
    }

    [HttpGet("addresses/search/city")]
    public async Task<IActionResult> SearchAddressesByCity(string city)
    {
        var addresses = await _addressService.SearchAddressesByCityAsync(city);
        return Ok(addresses);
    }

    [HttpGet("addresses/search/country")]
    public async Task<IActionResult> SearchAddressesByCountry(string country)
    {
        var addresses = await _addressService.SearchAddressesByCountryAsync(country);
        return Ok(addresses);
    }

    [HttpGet("addresses/search/primary")]
    public async Task<IActionResult> SearchAddressesByPrimary(bool isPrimary)
    {
        var addresses = await _addressService.SearchAddressesByPrimaryAsync(isPrimary);
        return Ok(addresses);
    }

    private string ResolveActorId()
    {
        if (User?.Identity?.IsAuthenticated != true)
            return string.Empty;

        var claimsUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return !string.IsNullOrWhiteSpace(claimsUserId)
            ? claimsUserId.Trim()
            : _currentUserService.UserId ?? string.Empty;
    }

    private async Task<(IActionResult? Denied, IReadOnlyList<string> Permissions)> RequirePermissionAsync(string requiredPermission)
    {
        if (User?.Identity?.IsAuthenticated != true)
            return (UnauthorizedError("Authentication is required."), Array.Empty<string>());

        var actorId = ResolveActorId();

        IReadOnlyList<string> permissions;
        var (found, dbPermissions) = await _userService.TryGetEffectivePermissionsAsync(actorId);
        if (found)
        {
            // DB effective permissions take strict precedence so revocations apply immediately.
            permissions = dbPermissions;
        }
        else
        {
            permissions = User.FindAll("permission")
                .Select(c => c.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        if (!PermissionCatalog.HasPermission(permissions, requiredPermission))
            return (ForbiddenError($"Missing required permission '{requiredPermission}'."), permissions);

        return (null, permissions);
    }

    private IActionResult? EnsureCanDelegate(IEnumerable<string>? requestedPermissions, IReadOnlyList<string> actorPermissions)
    {
        var excess = PermissionCatalog.FindExcessPermissions(requestedPermissions, actorPermissions);
        if (excess.Count > 0)
        {
            return ForbiddenError(
                $"Cannot grant permissions exceeding your own delegable permissions: {string.Join(", ", excess)}.");
        }

        return null;
    }

    private BadRequestObjectResult BadRequestError(string message) => BadRequest(new ApiErrorResponse
    {
        StatusCode = StatusCodes.Status400BadRequest,
        ErrorCode = ErrorCodes.BadRequest,
        Message = message,
        TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
        Path = HttpContext?.Request.Path.ToString() ?? string.Empty
    });

    private ObjectResult UnauthorizedError(string message) => StatusCode(StatusCodes.Status401Unauthorized, new ApiErrorResponse
    {
        StatusCode = StatusCodes.Status401Unauthorized,
        ErrorCode = ErrorCodes.Unauthorized,
        Message = message,
        TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
        Path = HttpContext?.Request.Path.ToString() ?? string.Empty
    });

    private ObjectResult ForbiddenError(string message) => StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse
    {
        StatusCode = StatusCodes.Status403Forbidden,
        ErrorCode = ErrorCodes.Forbidden,
        Message = message,
        TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
        Path = HttpContext?.Request.Path.ToString() ?? string.Empty
    });

    private NotFoundObjectResult NotFoundError(string message) => NotFound(new ApiErrorResponse
    {
        StatusCode = StatusCodes.Status404NotFound,
        ErrorCode = ErrorCodes.NotFound,
        Message = message,
        TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
        Path = HttpContext?.Request.Path.ToString() ?? string.Empty
    });
}
