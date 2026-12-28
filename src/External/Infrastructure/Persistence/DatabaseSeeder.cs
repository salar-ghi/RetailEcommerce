namespace Infrastructure.Persistence;

using Application.Common;
using Application.Helper;
using Domain.Enums;

public class DatabaseSeeder
{
    private const string SeededAdminPhone = "09108592503";
    private const string SeededAdminEmail = "salar.ghi1993@gmail.com";
    private const string SystemSeedActor = "system-seed";

    private static readonly string[] DefaultRoleNames =
    {
        "Manager",
        "Supplier",
        "Customer",
        "Admin",
        "SuperAdmin",
        "employee",
        "Developer",
        "Accountant"
    };

    private static readonly HashSet<string> PrivilegedSeededRoleNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Admin",
        "SuperAdmin",
        "Manager"
    };

    private readonly AppDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    public DatabaseSeeder(AppDbContext context, IPasswordHasher passwordHasher)
    {
        _context = context;
        _passwordHasher = passwordHasher;
    }

    public async Task SeedAsync()
    {
        // Ensure the database is created and migrations are applied once before seeding.
        await _context.Database.MigrateAsync();

        // Seed roles and ensure privileged seeded roles hold all catalog permissions
        await SeedRolesAsync();

        // Seed default admin user and ensure role + explicit catalog permissions
        await SeedUserAsync();

        // Seed default finance tenant, branches, chart of accounts, and default cash account at startup
        await SeedFinanceDefaultsAsync();

        // Seed banner placements that the application depends on.
        await SeedBannerPlacementsAsync();

        // Seed the default category tree used by the catalog.
        await SeedCategoriesAsync();
    }

    public Task SeedFinanceDefaultsAsync(CancellationToken cancellationToken = default) =>
        FinanceDefaultsSeeder.EnsureDefaultsAsync(
            _context,
            Application.DTOs.FinanceDefaults.TenantId,
            forceVerify: true,
            cancellationToken);

    /// <summary>
    /// Idempotently seeds default roles, grants all 129 catalog permissions to initial
    /// Admin/Manager roles (when lacking catalog permissions), and ensures the default
    /// seeded admin user exists, is linked to Admin/Manager, and holds explicit catalog grants.
    /// Safe to execute against both fresh and existing databases.
    /// </summary>
    public async Task SyncRolesAndAdminUserAsync()
    {
        await SeedRolesAsync();
        await SeedUserAsync();
    }

    private async Task SeedRolesAsync()
    {
        var now = DateTime.UtcNow;
        var existingRoles = await _context.Roles
            .AsTracking()
            .Include(r => r.RolePermissions)
            .Where(r => !r.IsDeleted)
            .ToListAsync();

        foreach (var roleName in DefaultRoleNames)
        {
            if (!existingRoles.Any(r => string.Equals(r.Name, roleName, StringComparison.OrdinalIgnoreCase)))
            {
                var role = new Role
                {
                    Name = roleName,
                    CreatedBy = SystemSeedActor,
                    ModifiedBy = SystemSeedActor,
                    CreatedTime = now,
                    ModifiedTime = now
                };
                _context.Roles.Add(role);
                existingRoles.Add(role);
            }
        }

        await _context.SaveChangesAsync();

        var rolesToBackfill = existingRoles
            .Where(r => PrivilegedSeededRoleNames.Contains(r.Name) || existingRoles.Count == 1)
            .ToList();

        var catalogKeys = PermissionCatalog.AllOrderedKeys;
        var addedAnyPermission = false;

        foreach (var role in rolesToBackfill)
        {
            var existingKeys = await _context.RolePermissions
                .AsNoTracking()
                .Where(rp => rp.RoleId == role.Id)
                .Select(rp => rp.PermissionKey)
                .ToListAsync();

            // Only backfill when the role has zero valid catalog permissions yet so intentional
            // partial edits made later through /roles are preserved across restarts.
            if (existingKeys.Any(PermissionCatalog.IsValid))
                continue;

            var existingSet = new HashSet<string>(existingKeys, StringComparer.Ordinal);
            foreach (var key in catalogKeys)
            {
                if (!existingSet.Contains(key))
                {
                    await _context.RolePermissions.AddAsync(new RolePermission
                    {
                        RoleId = role.Id,
                        PermissionKey = key,
                        GrantedAtUtc = now,
                        GrantedBy = SystemSeedActor
                    });
                    addedAnyPermission = true;
                }
            }
        }

        if (addedAnyPermission)
            await _context.SaveChangesAsync();
    }

    private async Task SeedUserAsync()
    {
        var now = DateTime.UtcNow;
        var user = await _context.Users
            .AsTracking()
            .AsSplitQuery()
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .Include(u => u.UserPermissions)
            .FirstOrDefaultAsync(u =>
                !u.IsDeleted &&
                (u.PhoneNumber == SeededAdminPhone ||
                 u.Username == SeededAdminPhone ||
                 u.Email == SeededAdminEmail));

        var isNewUser = false;
        if (user == null)
        {
            const string password = "12345678*";
            var passwordHash = _passwordHasher.HashPassword(password);

            user = new User
            {
                Id = Guid.NewGuid().ToString(),
                Username = SeededAdminPhone,
                PhoneNumber = SeededAdminPhone,
                FirstName = "Salar",
                LastName = "ghahremani",
                PasswordHash = passwordHash,
                IsActive = true,
                IsEmailConfirmed = true,
                IsAdmin = true,
                Email = SeededAdminEmail,
                RefreshToken = string.Empty,
                ProfilePictureUrl = string.Empty,
                CreatedBy = SystemSeedActor,
                ModifiedBy = SystemSeedActor,
                CreatedTime = now,
                ModifiedTime = now
            };
            _context.Users.Add(user);
            await _context.SaveChangesAsync();
            isNewUser = true;
        }

        var targetRoleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Admin", "Manager" };
        if (isNewUser)
        {
            targetRoleNames.Add("Supplier");
            targetRoleNames.Add("Customer");
        }

        var targetRoles = await _context.Roles
            .AsNoTracking()
            .Where(r => !r.IsDeleted)
            .ToListAsync();

        var rolesToLink = targetRoles
            .Where(r => targetRoleNames.Contains(r.Name) || targetRoles.Count == 1)
            .ToList();

        var changesMade = false;
        var effectiveBefore = PermissionCatalog.ResolveEffectivePermissions(user);
        var hasEffectiveCatalogPermission = effectiveBefore.Any(PermissionCatalog.IsValid);
        var hasAdminRoleLinkBefore = user.UserRoles.Any(ur =>
            !ur.IsDeleted &&
            ur.Role != null &&
            !ur.Role.IsDeleted &&
            PrivilegedSeededRoleNames.Contains(ur.Role.Name) &&
            string.Equals(ur.Role.Name, "Admin", StringComparison.OrdinalIgnoreCase));

        if (!user.IsAdmin && (isNewUser || !hasEffectiveCatalogPermission || !hasAdminRoleLinkBefore))
        {
            user.IsAdmin = true;
            user.ModifiedBy = SystemSeedActor;
            user.ModifiedTime = now;
            changesMade = true;
        }

        // Link Admin/Manager roles if not already linked (or reactivate if soft-deleted)
        foreach (var role in rolesToLink)
        {
            var existingLink = user.UserRoles.FirstOrDefault(ur => ur.RoleId == role.Id);
            if (existingLink == null)
            {
                await _context.UserRoles.AddAsync(new UserRole
                {
                    UserId = user.Id,
                    RoleId = role.Id,
                    CreatedBy = SystemSeedActor,
                    ModifiedBy = SystemSeedActor,
                    CreatedTime = now,
                    ModifiedTime = now
                });
                changesMade = true;
            }
            else if (existingLink.IsDeleted)
            {
                existingLink.IsDeleted = false;
                existingLink.ModifiedBy = SystemSeedActor;
                existingLink.ModifiedTime = now;
                changesMade = true;
            }
        }

        // Ensure the seeded admin user holds explicit catalog grants when lacking valid direct
        // permissions on first creation or unmigrated databases (never overwriting intentional partial edits).
        var existingDirectKeys = await _context.UserPermissions
            .AsNoTracking()
            .Where(up => up.UserId == user.Id)
            .Select(up => up.PermissionKey)
            .ToListAsync();

        if (isNewUser || (!existingDirectKeys.Any(PermissionCatalog.IsValid) && (!hasEffectiveCatalogPermission || !hasAdminRoleLinkBefore)))
        {
            var existingDirectSet = new HashSet<string>(existingDirectKeys, StringComparer.Ordinal);
            foreach (var key in PermissionCatalog.AllOrderedKeys)
            {
                if (!existingDirectSet.Contains(key))
                {
                    await _context.UserPermissions.AddAsync(new UserPermission
                    {
                        UserId = user.Id,
                        PermissionKey = key,
                        GrantedAtUtc = now,
                        GrantedBy = SystemSeedActor
                    });
                    changesMade = true;
                }
            }
        }

        if (changesMade)
            await _context.SaveChangesAsync();
    }

    private async Task SeedCategoriesAsync()
    {
        var categoryTree = new[]
        {
            new CategorySeedItem(
                "کالای دیجیتال",
                new CategorySeedItem(
                    "موبایل",
                    new CategorySeedItem("گوشی موبایل"),
                    new CategorySeedItem("لوازم جانبی موبایل")),
                new CategorySeedItem(
                    "کامپیوتر و لپ‌تاپ",
                    new CategorySeedItem("لپ‌تاپ و الترابوک"),
                    new CategorySeedItem("لوازم جانبی کامپیوتر"),
                    new CategorySeedItem("مانیتور"))),
            new CategorySeedItem(
                "ورزش و سفر",
                new CategorySeedItem(
                    "تجهیزات",
                    new CategorySeedItem("بدنسازی"),
                    new CategorySeedItem("کوهنوردی")),
                new CategorySeedItem("پوشاک ورزشی")),
            new CategorySeedItem(
                "عطر و ادکلن",
                new CategorySeedItem("عطر مردانه"),
                new CategorySeedItem("عطر زنانه"),
                new CategorySeedItem("برندهای محبوب"))
        };

        var existingRows = await _context.Categories
            .AsNoTracking()
            .Where(c => !c.IsDeleted)
            .Select(c => new { c.Id, c.Name, c.ParentId })
            .ToListAsync();

        var existingIdsByName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var row in existingRows)
        {
            existingIdsByName.TryAdd(row.Name, row.Id);
        }

        var currentLevel = new List<(CategorySeedItem Seed, int? ParentId)>(
            categoryTree.Select(root => (root, (int?)null)));

        while (currentLevel.Count > 0)
        {
            var pendingInserts = new List<(CategorySeedItem Seed, Category Entity)>();
            foreach (var (seed, parentId) in currentLevel)
            {
                if (!existingIdsByName.ContainsKey(seed.Name))
                {
                    var entity = new Category
                    {
                        Name = seed.Name,
                        Description = seed.Description,
                        ParentId = parentId,
                        ImageUrl = seed.ImageUrl
                    };
                    _context.Categories.Add(entity);
                    pendingInserts.Add((seed, entity));
                }
            }

            if (pendingInserts.Count > 0)
            {
                await _context.SaveChangesAsync();
                foreach (var (seed, entity) in pendingInserts)
                {
                    existingIdsByName.TryAdd(seed.Name, entity.Id);
                }
            }

            var nextLevel = new List<(CategorySeedItem Seed, int? ParentId)>();
            foreach (var (seed, _) in currentLevel)
            {
                if (seed.Children.Count == 0)
                    continue;

                if (existingIdsByName.TryGetValue(seed.Name, out var parentId))
                {
                    foreach (var child in seed.Children)
                    {
                        nextLevel.Add((child, parentId));
                    }
                }
            }

            currentLevel = nextLevel;
        }
    }

    private sealed class CategorySeedItem
    {
        public CategorySeedItem(string name, params CategorySeedItem[] children)
        {
            Name = name;
            Description = name;
            Children = children;
        }

        public string Name { get; }
        public string Description { get; init; }
        public string? ImageUrl { get; init; }
        public IReadOnlyCollection<CategorySeedItem> Children { get; }
    }

    private async Task SeedBannerPlacementsAsync()
    {
        var canonicalPlacements = new[]
        {
            new BannerPlacement
            {
                Id = 3,
                Name = "HOME TOP",
                Code = BannerPageCode.HOME_TOP,
                CreatedTime = new DateTime(2026, 2, 20, 9, 43, 36).AddTicks(2395852),
                ModifiedTime = new DateTime(2026, 2, 20, 13, 13, 36).AddTicks(2392581)
            },
            new BannerPlacement
            {
                Id = 4,
                Name = "HOME BOTTOM",
                Code = BannerPageCode.HOME_BOTTOM,
                CreatedTime = new DateTime(2026, 2, 20, 9, 43, 36).AddTicks(3233995),
                ModifiedTime = new DateTime(2026, 2, 20, 13, 13, 36).AddTicks(3233956)
            },
            new BannerPlacement
            {
                Id = 5,
                Name = "PRODUCT MID",
                Code = BannerPageCode.PRODUCT_MID,
                CreatedTime = new DateTime(2026, 2, 20, 9, 43, 36).AddTicks(3242640),
                ModifiedTime = new DateTime(2026, 2, 20, 13, 13, 36).AddTicks(3242623)
            },
            new BannerPlacement
            {
                Id = 6,
                Name = "PRODUCT TOP",
                Code = BannerPageCode.PRODUCT_TOP,
                CreatedTime = new DateTime(2026, 2, 20, 9, 43, 36).AddTicks(3243037),
                ModifiedTime = new DateTime(2026, 2, 20, 13, 13, 36).AddTicks(3243029)
            },
            new BannerPlacement
            {
                Id = 7,
                Name = "PRODUCT BOTTOM",
                Code = BannerPageCode.PRODUCT_BOTTOM,
                CreatedTime = new DateTime(2026, 2, 20, 9, 43, 36).AddTicks(3243338),
                ModifiedTime = new DateTime(2026, 2, 20, 13, 13, 36).AddTicks(3243331)
            }
        };

        var canonicalByCode = canonicalPlacements.ToDictionary(p => p.Code);
        var desiredPlacements = new List<BannerPlacement>(canonicalPlacements);
        var now = DateTime.UtcNow;

        foreach (var enumCode in Enum.GetValues<BannerPageCode>())
        {
            if (!canonicalByCode.ContainsKey(enumCode))
            {
                desiredPlacements.Add(new BannerPlacement
                {
                    Name = enumCode.ToString().Replace("_", " "),
                    Code = enumCode,
                    CreatedTime = now,
                    ModifiedTime = now
                });
            }
        }

        // Single round-trip fetch; write ONLY when rows are missing or changed.
        var existingByCode = await _context.BannerPlacement
            .AsTracking()
            .ToDictionaryAsync(p => p.Code);

        var missingCanonical = new List<BannerPlacement>();
        var missingAutoId = new List<BannerPlacement>();
        var hasUpdates = false;

        foreach (var target in desiredPlacements)
        {
            if (existingByCode.TryGetValue(target.Code, out var existing))
            {
                var changed =
                    !string.Equals(existing.Name, target.Name, StringComparison.Ordinal) ||
                    !string.Equals(existing.RecommendedSize, target.RecommendedSize, StringComparison.Ordinal) ||
                    existing.IsDeleted;

                if (changed)
                {
                    existing.Name = target.Name;
                    existing.RecommendedSize = target.RecommendedSize;
                    existing.IsDeleted = false;
                    existing.ModifiedTime = DateTime.UtcNow;
                    hasUpdates = true;
                }
            }
            else if (target.Id > 0)
            {
                missingCanonical.Add(target);
            }
            else
            {
                missingAutoId.Add(target);
            }
        }

        if (missingCanonical.Count > 0)
        {
            if (_context.Database.IsSqlServer())
            {
                var valuesSql = new List<string>(missingCanonical.Count);
                var parameters = new List<object>(missingCanonical.Count * 9);
                var pIdx = 0;

                foreach (var placement in missingCanonical)
                {
                    valuesSql.Add($"({{{pIdx}}}, {{{pIdx + 1}}}, {{{pIdx + 2}}}, {{{pIdx + 3}}}, {{{pIdx + 4}}}, {{{pIdx + 5}}}, {{{pIdx + 6}}}, {{{pIdx + 7}}}, {{{pIdx + 8}}})");
                    parameters.Add(placement.Id);
                    parameters.Add(placement.Name);
                    parameters.Add(placement.Code.ToString());
                    parameters.Add((object?)placement.RecommendedSize ?? string.Empty);
                    parameters.Add((object?)placement.CreatedBy ?? DBNull.Value);
                    parameters.Add(placement.CreatedTime);
                    parameters.Add(placement.ModifiedBy);
                    parameters.Add(placement.ModifiedTime);
                    parameters.Add(placement.IsDeleted);
                    pIdx += 9;
                }

                var sql = $@"
SET IDENTITY_INSERT [dbo].[BannerPlacement] ON;
MERGE [dbo].[BannerPlacement] AS target
USING (VALUES {string.Join(", ", valuesSql)})
    AS source ([Id], [Name], [Code], [RecommendedSize], [CreatedBy], [CreatedTime], [ModifiedBy], [ModifiedTime], [IsDeleted])
ON target.[Code] = source.[Code]
WHEN MATCHED THEN
    UPDATE SET
        [Name] = source.[Name],
        [RecommendedSize] = NULLIF(source.[RecommendedSize], N''),
        [ModifiedBy] = source.[ModifiedBy],
        [ModifiedTime] = source.[ModifiedTime],
        [IsDeleted] = source.[IsDeleted]
WHEN NOT MATCHED BY TARGET THEN
    INSERT ([Id], [Name], [Code], [RecommendedSize], [CreatedBy], [CreatedTime], [ModifiedBy], [ModifiedTime], [IsDeleted])
    VALUES (source.[Id], source.[Name], source.[Code], NULLIF(source.[RecommendedSize], N''), source.[CreatedBy], source.[CreatedTime], source.[ModifiedBy], source.[ModifiedTime], source.[IsDeleted]);
SET IDENTITY_INSERT [dbo].[BannerPlacement] OFF;";

                await _context.Database.ExecuteSqlRawAsync(sql, parameters.ToArray());
            }
            else
            {
                await _context.BannerPlacement.AddRangeAsync(missingCanonical);
                hasUpdates = true;
            }
        }

        if (missingAutoId.Count > 0)
        {
            await _context.BannerPlacement.AddRangeAsync(missingAutoId);
            hasUpdates = true;
        }

        if (hasUpdates)
        {
            await _context.SaveChangesAsync();
        }
    }
}
