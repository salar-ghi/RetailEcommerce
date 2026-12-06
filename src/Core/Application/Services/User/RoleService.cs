using Domain.Entities;

namespace Application.Services;
public class RoleService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly ICurrentUserService? _currentUserService;

    public RoleService(IUnitOfWork unitOfWork, IMapper mapper, ICurrentUserService? currentUserService = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _currentUserService = currentUserService;
    }

    public async Task<IEnumerable<RoleDto>> GetAllRolesAsync()
    {
        var roles = await _unitOfWork.Roles.GetAllWithPermissionsAsync();
        return _mapper.Map<IEnumerable<RoleDto>>(roles);
    }

    public async Task<RoleDto> GetRoleByIdAsync(int id)
    {
        var role = await _unitOfWork.Roles.GetByIdWithPermissionsAsync(id);
        if (role == null) throw new KeyNotFoundException($"Role with ID {id} not found.");
        return _mapper.Map<RoleDto>(role);
    }

    public async Task<RoleDto> AddRoleAsync(RoleDto roleDto)
    {
        ArgumentNullException.ThrowIfNull(roleDto);
        if (string.IsNullOrWhiteSpace(roleDto.Name))
            throw new ArgumentException("Role name is required.", nameof(roleDto));

        var validatedPermissions = PermissionCatalog.ValidateAndNormalize(roleDto.Permissions);
        var normalizedName = roleDto.Name.Trim();
        var existingRoles = await _unitOfWork.Roles.GetAllWithPermissionsAsync();
        if (existingRoles.Any(r => string.Equals(r.Name, normalizedName, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Role '{normalizedName}' already exists.", nameof(roleDto));

        var actorId = string.IsNullOrWhiteSpace(_currentUserService?.UserId)
            ? "system"
            : _currentUserService.UserId;
        var now = DateTime.UtcNow;

        var role = new Role
        {
            Name = normalizedName,
            CreatedBy = actorId,
            ModifiedBy = actorId,
            CreatedTime = now,
            ModifiedTime = now,
            RolePermissions = validatedPermissions.Select(key => new RolePermission
            {
                PermissionKey = key,
                GrantedAtUtc = now,
                GrantedBy = actorId
            }).ToList()
        };

        await _unitOfWork.Roles.AddAsync(role);
        await _unitOfWork.SaveChangesAsync();

        roleDto.Id = role.Id;
        roleDto.Name = role.Name;
        roleDto.Permissions = validatedPermissions;

        return _mapper.Map<RoleDto>(role);
    }

    public async Task<RoleDto> UpdateRoleAsync(RoleDto roleDto)
    {
        ArgumentNullException.ThrowIfNull(roleDto);
        if (string.IsNullOrWhiteSpace(roleDto.Name))
            throw new ArgumentException("Role name is required.", nameof(roleDto));

        var validatedPermissions = PermissionCatalog.ValidateAndNormalize(roleDto.Permissions);

        var role = await _unitOfWork.Roles.GetByIdWithPermissionsAsync(roleDto.Id, track: true);
        if (role == null) throw new KeyNotFoundException($"Role with ID {roleDto.Id} not found.");

        var normalizedName = roleDto.Name.Trim();
        var existingRoles = await _unitOfWork.Roles.GetAllWithPermissionsAsync();
        if (existingRoles.Any(r => r.Id != role.Id && string.Equals(r.Name, normalizedName, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Role '{normalizedName}' already exists.", nameof(roleDto));

        var actorId = string.IsNullOrWhiteSpace(_currentUserService?.UserId)
            ? "system"
            : _currentUserService.UserId;

        role.Name = normalizedName;
        role.ModifiedBy = actorId;
        role.ModifiedTime = DateTime.UtcNow;

        await _unitOfWork.Roles.ReplacePermissionsAsync(role.Id, validatedPermissions, actorId);
        await _unitOfWork.SaveChangesAsync();

        var reloaded = await _unitOfWork.Roles.GetByIdWithPermissionsAsync(role.Id);
        return _mapper.Map<RoleDto>(reloaded!);
    }

    public async Task DeleteRoleAsync(int id)
    {
        var role = await _unitOfWork.Roles.GetByIdAsync(id);
        if (role != null)
        {
            await _unitOfWork.Roles.DeleteAsync(role);
            await _unitOfWork.SaveChangesAsync();
        }
    }

    public async Task<IEnumerable<RoleDto>> SearchRolesByNameAsync(string name)
    {
        var roles = await _unitOfWork.Roles.SearchByNameAsync(name);
        return _mapper.Map<IEnumerable<RoleDto>>(roles);
    }
}