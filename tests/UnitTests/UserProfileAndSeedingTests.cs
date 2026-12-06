using System.Security.Claims;
using System.Text.Json;
using Application.Common;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Infrastructure.Data;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Options;
using Moq;
using Presentation.Controllers;
using Presentation.Models;
using Xunit;

namespace UnitTests;

public class UserProfileAndSeedingTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SqliteAppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly JwtTokenGenerator _jwtTokenGenerator;
    private readonly IOptions<JwtSettings> _jwtOptions;
    private readonly PasswordHasher _passwordHasher;

    private sealed class SqliteAppDbContext : AppDbContext
    {
        public SqliteAppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            AdaptForSqlite(modelBuilder);
        }
    }

    private static void AdaptForSqlite(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                var colType = property.GetColumnType();
                if (!string.IsNullOrEmpty(colType) && colType.Contains("max", StringComparison.OrdinalIgnoreCase))
                {
                    property.SetColumnType(property.ClrType == typeof(byte[]) ? "BLOB" : "TEXT");
                }

                if (property.IsConcurrencyToken && property.ClrType == typeof(byte[]))
                {
                    property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
                    property.SetDefaultValueSql("X'01'");
                }
            }
        }
    }

    public UserProfileAndSeedingTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        _dbContext = new SqliteAppDbContext(options);
        _dbContext.Database.EnsureCreated();

        var mockCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockCache.Object);

        var config = new TypeAdapterConfig();
        new UserMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);

        _jwtOptions = Options.Create(new JwtSettings
        {
            Key = "SuperSecretKeyForTestingUserProfileAndSeeding123!",
            Issuer = "TestIssuer",
            Audience = "TestAudience",
            ExpirationMinutes = 60,
            RefreshTokenExpirationDays = 30
        });
        _jwtTokenGenerator = new JwtTokenGenerator(_jwtOptions);
        _passwordHasher = new PasswordHasher();
    }

    [Fact]
    public async Task DatabaseSeeder_FreshAndExistingDb_GrantsAll128CatalogPermissions_AndPreservesLaterCustomizations()
    {
        var seeder = new DatabaseSeeder(_dbContext, _passwordHasher);

        // 1. Fresh DB seed creates roles, grants all 128 permissions to Admin/Manager, and links default user
        await seeder.SyncRolesAndAdminUserAsync();
        _dbContext.ChangeTracker.Clear();

        var seededUser = await _dbContext.Users
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .FirstOrDefaultAsync(u => u.PhoneNumber == "09108592503");

        Assert.NotNull(seededUser);
        Assert.True(seededUser.IsAdmin);
        var effectivePermissions = PermissionCatalog.ResolveEffectivePermissions(seededUser);
        Assert.Equal(128, effectivePermissions.Count);

        var customerRole = await _dbContext.Roles
            .Include(r => r.RolePermissions)
            .FirstAsync(r => r.Name == "Customer");
        Assert.Empty(customerRole.RolePermissions);

        // 2. Verify seeded user can call GET /api/User/users without 403 Forbidden
        var currentUser = CreateCurrentUser(seededUser.Id);
        var userService = new UserService(_unitOfWork, _mapper, _passwordHasher, currentUser, _jwtTokenGenerator, _jwtOptions);
        var roleService = new RoleService(_unitOfWork, _mapper, currentUser);
        var userRoleService = new UserRoleService(_unitOfWork, _mapper);
        var addressService = new UserAddressService(_unitOfWork, _mapper);
        var controller = new UserController(currentUser, userService, roleService, userRoleService, addressService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = BuildPrincipal(seededUser.Id) }
            }
        };

        var usersResult = Assert.IsType<OkObjectResult>(await controller.GetAllUsers());
        Assert.Equal(StatusCodes.Status200OK, usersResult.StatusCode);

        // 3. Simulate intentional partial edit on Manager role; re-running sync must NOT overwrite it
        var managerRole = await _dbContext.Roles.FirstAsync(r => r.Name == "Manager");
        await _unitOfWork.Roles.ReplacePermissionsAsync(managerRole.Id, new[] { PermissionCatalog.UsersRead }, "admin");
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        await seeder.SyncRolesAndAdminUserAsync();
        _dbContext.ChangeTracker.Clear();

        var managerAfterResync = await _dbContext.Roles
            .Include(r => r.RolePermissions)
            .FirstAsync(r => r.Id == managerRole.Id);
        Assert.Equal(new[] { PermissionCatalog.UsersRead }, managerAfterResync.RolePermissions.Select(p => p.PermissionKey).ToArray());
    }

    [Fact]
    public async Task DatabaseSeeder_BackfillsExistingUnmigratedDefaultUserAndSingleRole()
    {
        // Arrange: simulate existing DB from initial startup with 1 role (Manager) and 1 user (09108592503), zero permissions
        var legacyRole = new Role { Name = "Manager", CreatedBy = "old", ModifiedBy = "old" };
        await _dbContext.Roles.AddAsync(legacyRole);
        await _dbContext.SaveChangesAsync();

        var legacyUser = new User
        {
            Id = "legacy-default-user",
            Username = "09108592503",
            PhoneNumber = "09108592503",
            FirstName = "Salar",
            LastName = "ghahremani",
            Email = "salar.ghi1993@gmail.com",
            PasswordHash = _passwordHasher.HashPassword("12345678*"),
            IsActive = true,
            IsAdmin = false,
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            UserRoles = new List<UserRole>
            {
                new() { UserId = "legacy-default-user", RoleId = legacyRole.Id, CreatedBy = "old", ModifiedBy = "old" }
            }
        };
        await _dbContext.Users.AddAsync(legacyUser);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        // Act
        var seeder = new DatabaseSeeder(_dbContext, _passwordHasher);
        await seeder.SyncRolesAndAdminUserAsync();
        _dbContext.ChangeTracker.Clear();

        // Assert
        var reloaded = await _dbContext.Users
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .ThenInclude(r => r.RolePermissions)
            .FirstAsync(u => u.Id == "legacy-default-user");

        Assert.True(reloaded.IsAdmin);
        Assert.Contains(reloaded.UserRoles, ur => !ur.IsDeleted && ur.Role.Name == "Admin");
        Assert.Contains(reloaded.UserRoles, ur => !ur.IsDeleted && ur.Role.Name == "Manager");
        Assert.Equal(128, PermissionCatalog.ResolveEffectivePermissions(reloaded).Count);
    }

    [Fact]
    public async Task UserController_UpdateUser_AcceptsPermissionsAndStringRoleIds_AndReturnsSavedState()
    {
        var actor = await SeedActorAsync("admin-actor", new[] { "Admin" }, PermissionCatalog.AllOrderedKeys);
        var managerRole = new Role
        {
            Name = "Manager",
            CreatedBy = actor.Id,
            ModifiedBy = actor.Id,
            RolePermissions = new List<RolePermission>
            {
                new() { PermissionKey = "users.users.read", GrantedBy = actor.Id }
            }
        };
        await _dbContext.Roles.AddAsync(managerRole);
        var targetRole = new Role
        {
            Name = "CatalogViewer",
            CreatedBy = actor.Id,
            ModifiedBy = actor.Id,
            RolePermissions = new List<RolePermission>
            {
                new() { PermissionKey = "catalog.products.read", GrantedBy = actor.Id }
            }
        };
        await _dbContext.Roles.AddAsync(targetRole);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var currentUser = CreateCurrentUser(actor.Id);
        var userService = new UserService(_unitOfWork, _mapper, _passwordHasher, currentUser, _jwtTokenGenerator, _jwtOptions);
        var roleService = new RoleService(_unitOfWork, _mapper, currentUser);
        var userRoleService = new UserRoleService(_unitOfWork, _mapper);
        var addressService = new UserAddressService(_unitOfWork, _mapper);
        var controller = new UserController(currentUser, userService, roleService, userRoleService, addressService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = BuildPrincipal(actor.Id) }
            }
        };

        var addPayload = JsonSerializer.Deserialize<AddUserDto>($$"""
        {
          "firstName": "Nima",
          "lastName": "Karimi",
          "username": "nima",
          "email": "nima@example.com",
          "phoneNumber": "09125550001",
          "isAdmin": true,
          "roleIds": ["{{targetRole.Id}}"],
          "permissions": ["orders.orders.read"]
        }
        """, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        var addRes = Assert.IsType<OkObjectResult>(await controller.AddUser(addPayload));
        var addEnv = Assert.IsType<ApiResponse<object>>(addRes.Value);
        using var addDoc = JsonDocument.Parse(JsonSerializer.Serialize(addEnv.Data));
        var createdId = addDoc.RootElement.GetProperty("UserId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(createdId));
        Assert.True(addDoc.RootElement.GetProperty("IsAdmin").GetBoolean());

        var updatePayload = JsonSerializer.Deserialize<UserDto>($$"""
        {
          "id": "{{createdId}}",
          "firstName": "NimaUpdated",
          "lastName": "Karimi",
          "username": "nima",
          "email": "nima@example.com",
          "phoneNumber": "09125550001",
          "isAdmin": true,
          "roleIds": ["{{managerRole.Id}}"],
          "permissions": ["orders.orders.update", "users.users.read"]
        }
        """, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        var updateRes = Assert.IsType<OkObjectResult>(await controller.UpdateUser(createdId, updatePayload));
        var updatedDto = Assert.IsType<UserDto>(updateRes.Value);
        Assert.Equal("NimaUpdated", updatedDto.FirstName);
        Assert.Equal(new[] { "Manager" }, updatedDto.Roles);
        Assert.Equal(new[] { "orders.orders.update", "users.users.read" }, updatedDto.DirectPermissions);
        Assert.Contains("orders.orders.update", updatedDto.Permissions);
        Assert.Contains("users.users.read", updatedDto.Permissions);
    }

    [Fact]
    public async Task UserProfile_EnforcesRoleFieldLocks_IgnoresPrivilegeFields_AndValidatesFormats()
    {
        var customer = await SeedActorAsync("cust-1", new[] { "Customer" }, Array.Empty<string>(), "09120001001", "cust1@example.com");
        var analyst = await SeedActorAsync("analyst-1", new[] { "Analytics" }, new[] { "dashboard.analytics.read" }, "09120001002", "analyst@example.com");
        var warehouse = await SeedActorAsync("wh-1", new[] { "Warehouse" }, new[] { "inventory.stock.read" }, "09120001003", "wh@example.com");
        var manager = await SeedActorAsync("mgr-1", new[] { "Manager" }, new[] { PermissionCatalog.UsersUpdate }, "09120001004", "mgr@example.com");

        var controller = BuildUserController(customer.Id);

        // 1. Customer (zero admin permissions) can GET own profile and see defaults
        var getRes = Assert.IsType<OkObjectResult>(await controller.GetProfile());
        var profile = Assert.IsType<UserProfileDto>(getRes.Value);
        Assert.Equal("cust-1", profile.Id);
        Assert.Equal("/", profile.Preferences.PreferredLandingPage);
        Assert.Equal(10, profile.Preferences.ItemsPerPage);

        // 2. Customer sending unchanged locked fields + valid personal edits succeeds; data:image/webp supported
        var webpDataUri = "data:image/webp;base64,UklGRh4AAABXRUJQVlA4TBEAAAAvAAAAAAfQ//73v/+BiOh/AAA=";
        var custUpdate = await controller.UpdateProfile(new UpdateUserProfileDto
        {
            FirstName = "Mina",
            LastName = "Ahmadi",
            DisplayName = "Mina A.",
            Username = customer.Username,
            PhoneNumber = customer.PhoneNumber,
            JobTitle = "",
            Department = "",
            BranchName = "",
            EmployeeCode = "",
            NationalCode = "0012345678",
            BirthDate = "1375/04/15",
            City = "Tehran",
            Address = "Valiasr St.",
            EmergencyContact = "09129990000",
            Website = "https://bazarazad.shop",
            Description = "Customer bio",
            AvatarUrl = webpDataUri,
            Preferences = new UserPreferencesDto
            {
                PreferredLandingPage = "/orders",
                ItemsPerPage = 25,
                CompactMode = true,
                EmailNotifications = false,
                SmsNotifications = true,
                DesktopNotifications = false,
                DefaultAnalyticsRange = "30d",
                DefaultBranchName = "Tehran",
                DefaultWarehouseName = "Central"
            }
        });
        var custOk = Assert.IsType<OkObjectResult>(custUpdate);
        var custUpdated = Assert.IsType<UserProfileDto>(custOk.Value);
        Assert.Equal("Mina", custUpdated.FirstName);
        Assert.Equal(webpDataUri, custUpdated.AvatarUrl);
        Assert.Equal(25, custUpdated.Preferences.ItemsPerPage);
        Assert.False(custUpdated.IsAdmin);
        Assert.Equal(new[] { "Customer" }, custUpdated.Roles);

        // 3. Customer trying to modify jobTitle, branchName, or username gets 403 Forbidden
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { JobTitle = "CEO" })).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { BranchName = "HQ" })).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { Username = "other" })).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { PhoneNumber = "09999999999" })).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { EmployeeCode = "EMP-1" })).StatusCode);

        // 4. Format validations return 400 BadRequest
        Assert.IsType<BadRequestObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { Email = "bad-email" }));
        Assert.IsType<BadRequestObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { NationalCode = "1234" }));
        Assert.IsType<BadRequestObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { Website = "ftp://example.com" }));
        Assert.IsType<BadRequestObjectResult>(await controller.UpdateProfile(new UpdateUserProfileDto { AvatarUrl = "javascript:alert(1)" }));

        // 5. Pure Analytics can edit jobTitle/department, NOT branchName or employeeCode
        var analystController = BuildUserController(analyst.Id);
        var analystOk = Assert.IsType<OkObjectResult>(await analystController.UpdateProfile(new UpdateUserProfileDto
        {
            JobTitle = "BI Lead",
            Department = "Data"
        }));
        Assert.Equal("BI Lead", Assert.IsType<UserProfileDto>(analystOk.Value).JobTitle);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await analystController.UpdateProfile(new UpdateUserProfileDto { BranchName = "Tehran" })).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await analystController.UpdateProfile(new UpdateUserProfileDto { EmployeeCode = "EMP-2" })).StatusCode);

        // 6. Warehouse can edit jobTitle, department, branchName, NOT employeeCode/username/phone
        var whController = BuildUserController(warehouse.Id);
        var whOk = Assert.IsType<OkObjectResult>(await whController.UpdateProfile(new UpdateUserProfileDto
        {
            JobTitle = "Storekeeper",
            Department = "Logistics",
            BranchName = "West Depot"
        }));
        Assert.Equal("West Depot", Assert.IsType<UserProfileDto>(whOk.Value).BranchName);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await whController.UpdateProfile(new UpdateUserProfileDto { EmployeeCode = "EMP-3" })).StatusCode);

        // 6b. Privilege escalation fields in raw JSON are completely ignored by PUT /api/User/profile
        var escalationPayload = JsonSerializer.Deserialize<UpdateUserProfileDto>("""
        {
          "firstName": "StillCustomer",
          "isAdmin": true,
          "roles": ["Admin", "Manager"],
          "roleIds": [1, 2],
          "permissions": ["users.users.read", "users.roles.write"]
        }
        """, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var escOk = Assert.IsType<OkObjectResult>(await controller.UpdateProfile(escalationPayload));
        var escProfile = Assert.IsType<UserProfileDto>(escOk.Value);
        Assert.Equal("StillCustomer", escProfile.FirstName);
        Assert.False(escProfile.IsAdmin);
        Assert.Equal(new[] { "Customer" }, escProfile.Roles);
        Assert.Empty(escProfile.Permissions);

        var financePermUser = await SeedActorAsync("fin-perm-1", new[] { "Customer" }, new[] { "finance.transactions.read" }, "09120001005", "finperm@example.com");
        var finController = BuildUserController(financePermUser.Id);
        var finOk = Assert.IsType<OkObjectResult>(await finController.UpdateProfile(new UpdateUserProfileDto
        {
            JobTitle = "Accountant",
            Department = "Finance",
            BranchName = "Shiraz Branch"
        }));
        Assert.Equal("Shiraz Branch", Assert.IsType<UserProfileDto>(finOk.Value).BranchName);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(await finController.UpdateProfile(new UpdateUserProfileDto { Username = "fin-hack" })).StatusCode);

        // 7. Manager can edit username, phoneNumber, employeeCode; duplicate username rejected with 400
        var mgrController = BuildUserController(manager.Id);
        Assert.IsType<BadRequestObjectResult>(await mgrController.UpdateProfile(new UpdateUserProfileDto { Username = customer.Username }));
        var mgrOk = Assert.IsType<OkObjectResult>(await mgrController.UpdateProfile(new UpdateUserProfileDto
        {
            Username = "manager-renamed",
            PhoneNumber = "09120009999",
            EmployeeCode = "EMP-001",
            BranchName = "HQ"
        }));
        var mgrProfile = Assert.IsType<UserProfileDto>(mgrOk.Value);
        Assert.Equal("manager-renamed", mgrProfile.Username);
        Assert.Equal("09120009999", mgrProfile.PhoneNumber);
        Assert.Equal("EMP-001", mgrProfile.EmployeeCode);
    }

    [Fact]
    public async Task AuthController_ChangePassword_ValidatesCurrentPasswordAndPersistsNewHash()
    {
        var user = await SeedActorAsync("pw-user-1", new[] { "Customer" }, Array.Empty<string>(), "09127778899", "pw@example.com");
        var currentUser = CreateCurrentUser(user.Id);
        var userService = new UserService(_unitOfWork, _mapper, _passwordHasher, currentUser, _jwtTokenGenerator, _jwtOptions);
        var authController = new AuthController(userService, _jwtTokenGenerator, _jwtOptions)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = BuildPrincipal(user.Id) }
            }
        };

        // Wrong current password -> 400
        var wrongCurrent = Assert.IsType<BadRequestObjectResult>(await authController.ChangePassword(new ChangePasswordDto
        {
            CurrentPassword = "WrongPassword!",
            NewPassword = "NewSecret123"
        }));
        Assert.Equal(StatusCodes.Status400BadRequest, wrongCurrent.StatusCode);

        // Too short new password -> 400
        var shortNew = Assert.IsType<BadRequestObjectResult>(await authController.ChangePassword(new ChangePasswordDto
        {
            CurrentPassword = "Secret123!",
            NewPassword = "123"
        }));
        Assert.Equal(StatusCodes.Status400BadRequest, shortNew.StatusCode);

        // Valid password change -> 200 and login works with new password only
        var okRes = Assert.IsType<OkObjectResult>(await authController.ChangePassword(new ChangePasswordDto
        {
            CurrentPassword = "Secret123!",
            NewPassword = "NewStrongPassword!"
        }));
        var envelope = Assert.IsType<ApiResponse<object>>(okRes.Value);
        Assert.True(envelope.Success);
        Assert.Equal("رمز عبور با موفقیت تغییر یافت", envelope.Message);

        Assert.IsType<UnauthorizedObjectResult>(await authController.Login(new LoginDto
        {
            PhoneNumber = "09127778899",
            Password = "Secret123!"
        }));
        Assert.IsType<OkObjectResult>(await authController.Login(new LoginDto
        {
            PhoneNumber = "09127778899",
            Password = "NewStrongPassword!"
        }));
    }

    private UserController BuildUserController(string actorId)
    {
        var currentUser = CreateCurrentUser(actorId);
        var userService = new UserService(_unitOfWork, _mapper, _passwordHasher, currentUser, _jwtTokenGenerator, _jwtOptions);
        var roleService = new RoleService(_unitOfWork, _mapper, currentUser);
        var userRoleService = new UserRoleService(_unitOfWork, _mapper);
        var addressService = new UserAddressService(_unitOfWork, _mapper);

        return new UserController(currentUser, userService, roleService, userRoleService, addressService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = BuildPrincipal(actorId) }
            }
        };
    }

    private async Task<User> SeedActorAsync(
        string userId,
        IEnumerable<string> roleNames,
        IEnumerable<string> directPermissions,
        string? phone = null,
        string? email = null)
    {
        var assignedRoles = new List<UserRole>();
        foreach (var roleName in roleNames)
        {
            var role = await _dbContext.Roles.AsTracking().FirstOrDefaultAsync(r => r.Name == roleName);
            if (role == null)
            {
                role = new Role { Name = roleName, CreatedBy = "seed", ModifiedBy = "seed" };
                await _dbContext.Roles.AddAsync(role);
                await _dbContext.SaveChangesAsync();
            }

            assignedRoles.Add(new UserRole
            {
                UserId = userId,
                RoleId = role.Id,
                CreatedBy = "seed",
                ModifiedBy = "seed"
            });
        }

        var actualPhone = phone ?? $"0912{Math.Abs(userId.GetHashCode()) % 10000000:D7}";
        var user = new User
        {
            Id = userId,
            Username = actualPhone,
            PhoneNumber = actualPhone,
            FirstName = "Test",
            LastName = "User",
            Email = email ?? $"{userId}@example.com",
            PasswordHash = _passwordHasher.HashPassword("Secret123!"),
            IsActive = true,
            IsAdmin = false,
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            UserRoles = assignedRoles,
            UserPermissions = directPermissions.Select(p => new UserPermission
            {
                UserId = userId,
                PermissionKey = p,
                GrantedBy = "seed"
            }).ToList()
        };

        await _dbContext.Users.AddAsync(user);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();
        return user;
    }

    private static ClaimsPrincipal BuildPrincipal(string userId)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "TestAuth"));
    }

    private static ICurrentUserService CreateCurrentUser(string userId)
    {
        var mock = new Mock<ICurrentUserService>();
        mock.SetupGet(x => x.UserId).Returns(userId);
        mock.SetupGet(x => x.Claims).Returns(Array.Empty<Claim>());
        return mock.Object;
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
