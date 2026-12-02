namespace Domain.IRepositories;

public interface IUserRepository : IRepository<User, string> 
{
    Task<IEnumerable<User>> SearchByUsernameAsync(string username);
    Task<User> GetByRefreshTokenAsync(string refreshToken);
    Task<User> GetByUsernameAsync(string username);
    Task<User> GetByPhonenumberAsync(string phonenum);
    Task<User> GetByPhonenumberWithRolesAsync(string phonenum);
    Task<IEnumerable<User>> SearchByEmailAsync(string email);

    Task<IEnumerable<User>> GetAllWithRolesAsync();
    Task<User?> GetByIdWithPermissionsAsync(string id, bool track = false);
    Task ReplaceUserPermissionsAsync(string userId, IEnumerable<string> permissionKeys, string? grantedBy);
    Task ReplaceUserRolesAsync(string userId, IEnumerable<int> roleIds, string? modifiedBy);
}