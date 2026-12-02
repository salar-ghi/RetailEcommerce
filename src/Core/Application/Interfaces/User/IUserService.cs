using Application.Common;

namespace Application.Interfaces;

public interface IUserService
{
    Task<string> GenerateRefreshTokenAsync(User user);
    Task<User> ValidateRefreshTokenAsync(string refreshToken);
    Task RevokeRefreshTokenAsync(string refreshToken);

    Task<Result<string>> RegisterAsync(SignupDto dto);
    Task<AuthResult> AuthenticateAsync(LoginDto dto);
    Task<Result<string>> AddUserAsync(AddUserDto dto);

    Task<(bool Found, IReadOnlyList<string> Permissions)> TryGetEffectivePermissionsAsync(string userId);
    Task<IReadOnlyList<string>> GetRolePermissionsUnionAsync(IEnumerable<int> roleIds);
    Task<UserDto> UpdateUserPermissionsAsync(string userId, IEnumerable<string> permissions);

    //***********
    Task<IEnumerable<UserDto>> GetAllUsersAsync();
    Task<UserDto> GetUserByIdAsync(string id);
    Task UpdateUserAsync(UserDto userDto);
    Task DeleteUserAsync(string id);
    Task<IEnumerable<UserDto>> SearchUsersByUsernameAsync(string username);
    Task<IEnumerable<UserDto>> SearchUsersByEmailAsync(string email);
}
