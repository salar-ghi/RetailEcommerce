namespace Infrastructure.Repositories;

public class UserRepository : Repository<User, string>, IUserRepository
{
    public UserRepository(AppDbContext context) : base(context) { }

    public async Task<IEnumerable<User>> SearchByUsernameAsync(string username)
    {
        return await _context.Users
            .AsSplitQuery()
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .Where(u => !u.IsDeleted && u.Username.Contains(username))
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<User>> SearchByEmailAsync(string email)
    {
        return await _context.Users
            .AsSplitQuery()
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .Where(u => !u.IsDeleted && u.Email != null && u.Email.Contains(email))
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<User> GetByUsernameAsync(string username)
    {
        return await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => !u.IsDeleted && u.Username == username);
    }

    public async Task<User> GetByPhonenumberAsync(string phonenum)
    {
        return await _context.Users
            .AsNoTracking()
            .Where(z => !z.IsDeleted && z.PhoneNumber == phonenum)
            .FirstOrDefaultAsync();
    }

    public async Task<User> GetByPhonenumberWithRolesAsync(string phonenum)
    {
        var normalized = Application.Common.TextNormalizationHelper.NormalizeDigits(phonenum);
        if (string.IsNullOrEmpty(normalized))
            return null!;

        return await _context.Users
            .AsTracking()
            .AsSplitQuery()
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .FirstOrDefaultAsync(u =>
                !u.IsDeleted &&
                (u.PhoneNumber == normalized ||
                 u.Username == normalized ||
                 u.Email == normalized));
    }

    public async Task<User> GetByRefreshTokenAsync(string refreshToken)
    {
        return await _context.Users
            .AsTracking()
            .AsSplitQuery()
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .FirstOrDefaultAsync(u => !u.IsDeleted && u.RefreshToken == refreshToken);
    }

    public async Task<IEnumerable<User>> GetAllWithRolesAsync()
    {
        return await _context.Users
            .AsSplitQuery()
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .Where(u => !u.IsDeleted)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<User?> GetByIdWithPermissionsAsync(string id, bool track = false)
    {
        var query = _context.Users
            .AsSplitQuery()
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .Where(u => u.Id == id && !u.IsDeleted);

        return track
            ? await query.AsTracking().FirstOrDefaultAsync()
            : await query.AsNoTracking().FirstOrDefaultAsync();
    }

    public async Task<User?> GetByIdWithProfileAsync(string id, bool track = false)
    {
        var query = _context.Users
            .AsSplitQuery()
            .Include(u => u.Profile)
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .Where(u => u.Id == id && !u.IsDeleted);

        return track
            ? await query.AsTracking().FirstOrDefaultAsync()
            : await query.AsNoTracking().FirstOrDefaultAsync();
    }

    public async Task AddProfileAsync(UserProfile profile)
    {
        await _context.UserProfiles.AddAsync(profile);
    }

    public async Task<bool> IsUsernameTakenAsync(string username, string? excludeUserId = null)
    {
        var normalized = username.Trim().ToLowerInvariant();
        return await _context.Users.AnyAsync(u =>
            (excludeUserId == null || u.Id != excludeUserId) &&
            u.Username != null &&
            u.Username.ToLower() == normalized);
    }

    public async Task<bool> IsEmailTakenAsync(string email, string? excludeUserId = null)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return await _context.Users.AnyAsync(u =>
            (excludeUserId == null || u.Id != excludeUserId) &&
            u.Email != null &&
            u.Email.ToLower() == normalized);
    }

    public async Task<bool> IsPhoneNumberTakenAsync(string phoneNumber, string? excludeUserId = null)
    {
        var normalized = phoneNumber.Trim();
        return await _context.Users.AnyAsync(u =>
            !u.IsDeleted &&
            (excludeUserId == null || u.Id != excludeUserId) &&
            u.PhoneNumber == normalized);
    }

    public async Task ReplaceUserPermissionsAsync(string userId, IEnumerable<string> permissionKeys, string? grantedBy)
    {
        var desired = new HashSet<string>(
            (permissionKeys ?? Enumerable.Empty<string>())
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim()),
            StringComparer.Ordinal);

        var existing = await _context.UserPermissions
            .AsTracking()
            .Where(up => up.UserId == userId)
            .ToListAsync();

        var existingSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var up in existing)
        {
            if (!desired.Contains(up.PermissionKey))
                _context.UserPermissions.Remove(up);
            else
                existingSet.Add(up.PermissionKey);
        }

        var now = DateTime.UtcNow;
        foreach (var key in desired)
        {
            if (!existingSet.Contains(key))
            {
                await _context.UserPermissions.AddAsync(new UserPermission
                {
                    UserId = userId,
                    PermissionKey = key,
                    GrantedAtUtc = now,
                    GrantedBy = grantedBy
                });
            }
        }
    }

    public async Task ReplaceUserRolesAsync(string userId, IEnumerable<int> roleIds, string? modifiedBy)
    {
        var desired = new HashSet<int>(roleIds ?? Enumerable.Empty<int>());
        var existing = await _context.UserRoles
            .AsTracking()
            .Where(ur => ur.UserId == userId)
            .ToListAsync();

        var now = DateTime.UtcNow;
        var seen = new HashSet<int>();

        foreach (var ur in existing)
        {
            seen.Add(ur.RoleId);
            if (desired.Contains(ur.RoleId))
            {
                ur.IsDeleted = false;
                ur.ModifiedBy = modifiedBy ?? string.Empty;
                ur.ModifiedTime = now;
            }
            else
            {
                ur.IsDeleted = true;
                ur.ModifiedBy = modifiedBy ?? string.Empty;
                ur.ModifiedTime = now;
            }
        }

        foreach (var roleId in desired)
        {
            if (!seen.Contains(roleId))
            {
                await _context.UserRoles.AddAsync(new UserRole
                {
                    UserId = userId,
                    RoleId = roleId,
                    CreatedBy = modifiedBy,
                    ModifiedBy = modifiedBy ?? string.Empty,
                    CreatedTime = now,
                    ModifiedTime = now
                });
            }
        }
    }
}