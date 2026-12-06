namespace Infrastructure.Repositories;

public class RoleRepository : Repository<Role, int>, IRoleRepository
{
    public RoleRepository(AppDbContext context) : base(context) { }

    public async Task<IEnumerable<Role>> SearchByNameAsync(string name)
    {
        return await _context.Roles
            .Include(r => r.RolePermissions)
            .Where(r => !r.IsDeleted && r.Name.Contains(name))
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<Role>> GetAllWithPermissionsAsync()
    {
        return await _context.Roles
            .Include(r => r.RolePermissions)
            .Where(r => !r.IsDeleted)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<Role?> GetByIdWithPermissionsAsync(int id, bool track = false)
    {
        var query = _context.Roles
            .Include(r => r.RolePermissions)
            .Where(r => r.Id == id && !r.IsDeleted);

        return track
            ? await query.AsTracking().FirstOrDefaultAsync()
            : await query.AsNoTracking().FirstOrDefaultAsync();
    }

    public async Task<IEnumerable<Role>> GetByIdsWithPermissionsAsync(IEnumerable<int> ids)
    {
        var idList = ids?.Distinct().ToList() ?? new List<int>();
        if (idList.Count == 0)
            return Array.Empty<Role>();

        return await _context.Roles
            .Include(r => r.RolePermissions)
            .Where(r => !r.IsDeleted && idList.Contains(r.Id))
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task ReplacePermissionsAsync(int roleId, IEnumerable<string> permissionKeys, string? grantedBy)
    {
        var desired = new HashSet<string>(
            (permissionKeys ?? Enumerable.Empty<string>())
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim()),
            StringComparer.Ordinal);

        var existing = await _context.RolePermissions
            .AsTracking()
            .Where(rp => rp.RoleId == roleId)
            .ToListAsync();

        var existingSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rp in existing)
        {
            if (!desired.Contains(rp.PermissionKey))
                _context.RolePermissions.Remove(rp);
            else
                existingSet.Add(rp.PermissionKey);
        }

        var now = DateTime.UtcNow;
        foreach (var key in desired)
        {
            if (!existingSet.Contains(key))
            {
                await _context.RolePermissions.AddAsync(new RolePermission
                {
                    RoleId = roleId,
                    PermissionKey = key,
                    GrantedAtUtc = now,
                    GrantedBy = grantedBy
                });
            }
        }
    }
}