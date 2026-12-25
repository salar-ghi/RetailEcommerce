using Application.Common;

namespace Application.Interfaces;

public interface IUserService
{
    Task<string> GenerateRefreshTokenAsync(User user);
    Task<User> ValidateRefreshTokenAsync(string refreshToken);
    Task RevokeRefreshTokenAsync(string refreshToken);

    Task<Result<string>> RegisterAsync(SignupDto dto);
    Task<string?> FindUserIdByPhoneNumberAsync(string phoneNumber) => Task.FromResult<string?>(null);
    Task<AuthResult> AuthenticateAsync(LoginDto dto);
    Task<Result<string>> AddUserAsync(AddUserDto dto);

    Task<(bool Found, IReadOnlyList<string> Permissions)> TryGetEffectivePermissionsAsync(string userId);
    Task<IReadOnlyList<string>> GetRolePermissionsUnionAsync(IEnumerable<int> roleIds);
    Task<UserDto> UpdateUserPermissionsAsync(string userId, IEnumerable<string> permissions);
    UserDto MapUserDto(User user);

    Task<UserProfileDto> GetProfileAsync(string userId);
    Task<UserProfileDto> UpdateProfileAsync(string userId, UpdateUserProfileDto dto);
    Task<Result<string>> ChangePasswordAsync(string userId, ChangePasswordDto dto);

    //***********
    Task<IEnumerable<UserDto>> GetAllUsersAsync();
    Task<PagedResultDto<UserListItemDto>> GetUsersPagedAsync(UserQueryParams query, CancellationToken cancellationToken = default);
    Task<UserDto> GetUserByIdAsync(string id);
    Task<UserDto> UpdateUserAsync(UserDto userDto);
    Task DeleteUserAsync(string id);
    Task<IEnumerable<UserDto>> SearchUsersByUsernameAsync(string username);
    Task<IEnumerable<UserDto>> SearchUsersByEmailAsync(string email);
}
