namespace Application.Mapping;

public class UserMappingProfile : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<User, UserDto>()
            .Map(dest => dest.FirstName, src => src.FirstName ?? string.Empty)
            .Map(dest => dest.LastName, src => src.LastName ?? string.Empty)
            .Map(dest => dest.Username, src => src.Username ?? string.Empty)
            .Map(dest => dest.Email, src => src.Email ?? string.Empty)
            .Map(dest => dest.PhoneNumber, src => src.PhoneNumber ?? string.Empty)
            .Map(dest => dest.IsAdmin, src => src.IsAdmin)
            .Map(dest => dest.Roles, src => src.UserRoles
                .Where(ur => !ur.IsDeleted && ur.Role != null && !ur.Role.IsDeleted && !string.IsNullOrWhiteSpace(ur.Role.Name))
                .Select(ur => ur.Role.Name.Trim())
                .Distinct()
                .ToList())
            .Map(dest => dest.RoleIds, src => src.UserRoles
                .Where(ur => !ur.IsDeleted && ur.Role != null && !ur.Role.IsDeleted)
                .Select(ur => ur.RoleId)
                .Distinct()
                .ToList())
            .Map(dest => dest.DirectPermissions, src => src.UserPermissions
                .Where(up => !string.IsNullOrWhiteSpace(up.PermissionKey))
                .Select(up => up.PermissionKey.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList())
            .Map(dest => dest.Permissions, src => PermissionCatalog.ResolveEffectivePermissions(src));

        config.NewConfig<UserDto, User>()
            .Ignore(dest => dest.UserRoles)
            .Ignore(dest => dest.UserPermissions);

        config.NewConfig<Role, RoleDto>()
            .Map(dest => dest.Permissions, src => PermissionCatalog.ResolveRolePermissions(src));

        config.NewConfig<RoleDto, Role>()
            .Ignore(dest => dest.RolePermissions)
            .Ignore(dest => dest.UserRoles);
        config.NewConfig<UserRole, UserRoleDto>().TwoWays();
        config.NewConfig<UserRoleDto, UserRole>()
            .Ignore(dest => dest.Id);
        config.NewConfig<UserAddress, UserAddressDto>()
            .Map(dest => dest.Coordinates, src => src.Latitude.HasValue && src.Longitude.HasValue
                ? new LocationCoordinatesDto
                {
                    Latitude = src.Latitude.Value,
                    Longitude = src.Longitude.Value
                }
                : null)
            .Ignore(dest => dest.Address)
            .Ignore(dest => dest.IsDefault);

        config.NewConfig<UserAddressDto, UserAddress>()
            .Ignore(dest => dest.Coordinates)
            .Ignore(dest => dest.User);
    }
}
