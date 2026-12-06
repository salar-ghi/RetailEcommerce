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
    Task<User?> GetByIdWithProfileAsync(string id, bool track = false);
    Task AddProfileAsync(UserProfile profile);
    Task<bool> IsUsernameTakenAsync(string username, string? excludeUserId = null);
    Task<bool> IsEmailTakenAsync(string email, string? excludeUserId = null);
    Task<bool> IsPhoneNumberTakenAsync(string phoneNumber, string? excludeUserId = null);
    Task ReplaceUserPermissionsAsync(string userId, IEnumerable<string> permissionKeys, string? grantedBy);
    Task ReplaceUserRolesAsync(string userId, IEnumerable<int> roleIds, string? modifiedBy);
}