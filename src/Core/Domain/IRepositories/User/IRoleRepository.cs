namespace Domain.IRepositories;

public interface IRoleRepository : IRepository<Role, int> 
{
    Task<IEnumerable<Role>> SearchByNameAsync(string name);
    Task<IEnumerable<Role>> GetAllWithPermissionsAsync();
    Task<Role?> GetByIdWithPermissionsAsync(int id, bool track = false);
    Task<IEnumerable<Role>> GetByIdsWithPermissionsAsync(IEnumerable<int> ids);
    Task ReplacePermissionsAsync(int roleId, IEnumerable<string> permissionKeys, string? grantedBy);
}
