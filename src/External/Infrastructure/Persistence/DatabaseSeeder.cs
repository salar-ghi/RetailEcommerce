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
    /// Idempotently seeds default roles, grants all 128 catalog permissions to initial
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

        foreach (var category in categoryTree)
        {
            await SeedCategoryAsync(category);
        }
    }

    private async Task SeedCategoryAsync(CategorySeedItem categorySeed, int? parentId = null)
    {
        var category = await _context.Categories
            .FirstOrDefaultAsync(c => c.Name == categorySeed.Name && !c.IsDeleted);

        if (category is null)
        {
            category = new Category
            {
                Name = categorySeed.Name,
                Description = categorySeed.Description,
                ParentId = parentId,
                ImageUrl = categorySeed.ImageUrl
            };

            _context.Categories.Add(category);
            await _context.SaveChangesAsync();
        }

        foreach (var childCategory in categorySeed.Children)
        {
            await SeedCategoryAsync(childCategory, category.Id);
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
        var placements = new[]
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

        foreach (var placement in placements)
        {
            await _context.Database.ExecuteSqlInterpolatedAsync($@"
SET IDENTITY_INSERT [dbo].[BannerPlacement] ON;

MERGE [dbo].[BannerPlacement] AS target
USING (VALUES ({placement.Id}, {placement.Name}, {placement.Code.ToString()}, {placement.RecommendedSize}, {placement.CreatedBy}, {placement.CreatedTime}, {placement.ModifiedBy}, {placement.ModifiedTime}, {placement.IsDeleted}))
    AS source ([Id], [Name], [Code], [RecommendedSize], [CreatedBy], [CreatedTime], [ModifiedBy], [ModifiedTime], [IsDeleted])
ON target.[Code] = source.[Code]
WHEN MATCHED THEN
    UPDATE SET
        [Name] = source.[Name],
        [RecommendedSize] = source.[RecommendedSize],
        [CreatedBy] = source.[CreatedBy],
        [CreatedTime] = source.[CreatedTime],
        [ModifiedBy] = source.[ModifiedBy],
        [ModifiedTime] = source.[ModifiedTime],
        [IsDeleted] = source.[IsDeleted]
WHEN NOT MATCHED BY TARGET THEN
    INSERT ([Id], [Name], [Code], [RecommendedSize], [CreatedBy], [CreatedTime], [ModifiedBy], [ModifiedTime], [IsDeleted])
    VALUES (source.[Id], source.[Name], source.[Code], source.[RecommendedSize], source.[CreatedBy], source.[CreatedTime], source.[ModifiedBy], source.[ModifiedTime], source.[IsDeleted]);

SET IDENTITY_INSERT [dbo].[BannerPlacement] OFF;");
        }
    }
}
