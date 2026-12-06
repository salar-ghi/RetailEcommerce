using System.IdentityModel.Tokens.Jwt;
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
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using Presentation.Controllers;
using Presentation.Models;
using Xunit;

namespace UnitTests;

public class AuthCookiesAndPermissionsTests : IDisposable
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

    public AuthCookiesAndPermissionsTests()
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
            Key = "SuperSecretKeyForTestingAuthCookiesAndPermissions123!",
            Issuer = "TestIssuer",
            Audience = "TestAudience",
            ExpirationMinutes = 60,
            RefreshTokenExpirationDays = 30
        });
        _jwtTokenGenerator = new JwtTokenGenerator(_jwtOptions);
        _passwordHasher = new PasswordHasher();
    }

    [Fact]
    public void PermissionCatalog_ValidatesStorePanelKeys_RejectsInvalidAndLegacyStrings_AndNeverExpandsIsAdmin()
    {
        // 32 features across 10 modules x 4 actions = 128 canonical keys matching store-panel/src/lib/access.ts
        Assert.Equal(128, PermissionCatalog.AllKeys.Count);

        var normalized = PermissionCatalog.ValidateAndNormalize(new[]
        {
            " CATALOG.Products.Read ",
            "inventory.inputs.write",
            "catalog.products.read"
        });
        Assert.Equal(new[] { "catalog.products.read", "inventory.inputs.write" }, normalized);

        Assert.False(PermissionCatalog.IsValid("all"));
        Assert.False(PermissionCatalog.IsValid("read"));
        Assert.False(PermissionCatalog.IsValid("catalog.products.sudo"));
        Assert.Throws<ArgumentException>(() => PermissionCatalog.ValidateAndNormalize(new[] { "all" }));
        Assert.Throws<ArgumentException>(() => PermissionCatalog.ValidateAndNormalize(new[] { "catalog.unknown.read" }));

        // IsAdmin = true without explicit permissions must yield ZERO effective permissions
        var adminWithoutGrants = new User
        {
            Id = "u-admin",
            IsAdmin = true,
            UserRoles = new List<UserRole>
            {
                new() { Role = new Role { Name = "Admin", RolePermissions = new List<RolePermission>() } }
            },
            UserPermissions = new List<UserPermission>()
        };
        Assert.Empty(PermissionCatalog.ResolveEffectivePermissions(adminWithoutGrants));

        // Legacy string already in DB stays literal and is never silently expanded to 128 keys
        var legacyUser = new User
        {
            Id = "u-legacy",
            UserPermissions = new List<UserPermission> { new() { PermissionKey = "all" } }
        };
        Assert.Equal(new[] { "all" }, PermissionCatalog.ResolveEffectivePermissions(legacyUser));
    }

    [Fact]
    public async Task AuthController_LoginRefreshAndLogout_SetsHttpOnlySecureSameSiteNoneCookies_AndReturnsPermissionUnion()
    {
        var role = new Role
        {
            Name = "CatalogEditor",
            CreatedBy = "seed",
            ModifiedBy = "seed",
            RolePermissions = new List<RolePermission>
            {
                new() { PermissionKey = "catalog.products.read", GrantedBy = "seed" },
                new() { PermissionKey = "catalog.products.write", GrantedBy = "seed" }
            }
        };
        await _dbContext.Roles.AddAsync(role);
        await _dbContext.SaveChangesAsync();

        var user = new User
        {
            Id = "auth-user-1",
            FirstName = "Ali",
            LastName = "Rezaei",
            Username = "09120001122",
            PhoneNumber = "09120001122",
            Email = "ali@example.com",
            PasswordHash = _passwordHasher.HashPassword("Secret123!"),
            IsActive = true,
            IsAdmin = true,
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            UserRoles = new List<UserRole>
            {
                new() { UserId = "auth-user-1", RoleId = role.Id, CreatedBy = "seed", ModifiedBy = "seed" }
            },
            UserPermissions = new List<UserPermission>
            {
                new() { UserId = "auth-user-1", PermissionKey = "marketing.banners.read", GrantedBy = "seed" },
                new() { UserId = "auth-user-1", PermissionKey = "catalog.products.read", GrantedBy = "seed" }
            }
        };
        await _dbContext.Users.AddAsync(user);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var currentUser = CreateCurrentUser("auth-user-1");
        var userService = new UserService(_unitOfWork, _mapper, _passwordHasher, currentUser, _jwtTokenGenerator, _jwtOptions);
        var authController = new AuthController(userService, _jwtTokenGenerator, _jwtOptions);

        // 1. Login sets HttpOnly; Secure; SameSite=None refreshToken cookie AND returns union of permissions
        var loginHttp = new DefaultHttpContext();
        authController.ControllerContext = new ControllerContext { HttpContext = loginHttp };

        var loginResult = await authController.Login(new LoginDto { PhoneNumber = "09120001122", Password = "Secret123!" });
        var loginOk = Assert.IsType<OkObjectResult>(loginResult);
        var loginSetCookie = loginHttp.Response.Headers.SetCookie.ToString();
        Assert.Contains("refreshToken=", loginSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", loginSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", loginSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=none", loginSetCookie, StringComparison.OrdinalIgnoreCase);

        var envelope = Assert.IsType<ApiResponse<object>>(loginOk.Value);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(envelope.Data));
        var accessToken = json.RootElement.GetProperty("Token").GetString()!;
        var initialRefreshToken = json.RootElement.GetProperty("RefreshToken").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(initialRefreshToken));

        var userJson = json.RootElement.GetProperty("User");
        var returnedPermissions = userJson.GetProperty("Permissions").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Equal(
            new[] { "catalog.products.read", "catalog.products.write", "marketing.banners.read" },
            returnedPermissions);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(accessToken);
        var jwtPerms = jwt.Claims.Where(c => c.Type == "permission").Select(c => c.Value).OrderBy(x => x).ToArray();
        Assert.Equal(returnedPermissions, jwtPerms);

        // 2. Refresh reads Request.Cookies["refreshToken"] when model body is null/empty and rotates cookie
        var refreshHttp = new DefaultHttpContext();
        refreshHttp.Request.Headers["Cookie"] = $"refreshToken={Uri.EscapeDataString(initialRefreshToken)}";
        authController.ControllerContext = new ControllerContext { HttpContext = refreshHttp };

        var refreshResult = await authController.Refresh(null);
        var refreshOk = Assert.IsType<OkObjectResult>(refreshResult);
        var refreshSetCookie = refreshHttp.Response.Headers.SetCookie.ToString();
        Assert.Contains("refreshToken=", refreshSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", refreshSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", refreshSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=none", refreshSetCookie, StringComparison.OrdinalIgnoreCase);

        var refreshEnv = Assert.IsType<ApiResponse<object>>(refreshOk.Value);
        using var refreshJson = JsonDocument.Parse(JsonSerializer.Serialize(refreshEnv.Data));
        var rotatedRefreshToken = refreshJson.RootElement.GetProperty("RefreshToken").GetString()!;
        Assert.NotEqual(initialRefreshToken, rotatedRefreshToken);
        var refreshUser = refreshJson.RootElement.GetProperty("User");
        Assert.Equal("auth-user-1", refreshUser.GetProperty("Id").GetString());
        Assert.True(refreshUser.GetProperty("IsAdmin").GetBoolean());
        Assert.Equal(returnedPermissions, refreshUser.GetProperty("Permissions").EnumerateArray().Select(e => e.GetString()!).ToArray());

        // 3. Replaying old token fails with 401
        var replayHttp = new DefaultHttpContext();
        authController.ControllerContext = new ControllerContext { HttpContext = replayHttp };
        var replayResult = await authController.Refresh(new RefreshModel { RefreshToken = initialRefreshToken });
        Assert.IsType<UnauthorizedObjectResult>(replayResult);

        // 4. Logout clears cookie and revokes DB refresh token
        var logoutHttp = new DefaultHttpContext();
        logoutHttp.Request.Headers["Cookie"] = $"refreshToken={Uri.EscapeDataString(rotatedRefreshToken)}";
        authController.ControllerContext = new ControllerContext { HttpContext = logoutHttp };
        await authController.Logout(null);

        var afterLogout = await authController.Refresh(new RefreshModel { RefreshToken = rotatedRefreshToken });
        Assert.IsType<UnauthorizedObjectResult>(afterLogout);
    }

    [Fact]
    public async Task RoleAndUserServices_PersistAndUpdatePermissionsAtomically_AndEnforceExplicitAdminGrants()
    {
        var currentUser = CreateCurrentUser("actor-1");
        var roleService = new RoleService(_unitOfWork, _mapper, currentUser);
        var userService = new UserService(_unitOfWork, _mapper, _passwordHasher, currentUser, _jwtTokenGenerator, _jwtOptions);

        // Create role with catalog permissions
        var createdRole = await roleService.AddRoleAsync(new RoleDto
        {
            Name = "WarehouseLead",
            Permissions = new List<string> { "inventory.inputs.write", "catalog.products.read" }
        });
        Assert.True(createdRole.Id > 0);

        var roles = (await roleService.GetAllRolesAsync()).ToList();
        var loadedRole = Assert.Single(roles);
        Assert.Equal(new[] { "catalog.products.read", "inventory.inputs.write" }, loadedRole.Permissions);

        // Update role permissions cleanly without PK/soft-delete collisions
        await roleService.UpdateRoleAsync(new RoleDto
        {
            Id = createdRole.Id,
            Name = "WarehouseLead",
            Permissions = new List<string> { "inventory.stock.read" }
        });
        await roleService.UpdateRoleAsync(new RoleDto
        {
            Id = createdRole.Id,
            Name = "WarehouseLead",
            Permissions = new List<string> { "inventory.stock.read", "inventory.inputs.write" }
        });
        var updatedRole = await roleService.GetRoleByIdAsync(createdRole.Id);
        Assert.Equal(new[] { "inventory.inputs.write", "inventory.stock.read" }, updatedRole.Permissions);

        // Reject invalid key
        await Assert.ThrowsAsync<ArgumentException>(() => roleService.AddRoleAsync(new RoleDto
        {
            Name = "BadRole",
            Permissions = new List<string> { "not.valid.key" }
        }));

        // Reject new IsAdmin without explicit grants
        var rejectedAdmin = await userService.AddUserAsync(new AddUserDto
        {
            FirstName = "No",
            LastName = "Perms",
            Email = "noperms@example.com",
            PhoneNumber = "09123334455",
            RoleIds = new List<int> { createdRole.Id },
            IsAdmin = true,
            Permissions = new List<string>()
        });
        Assert.False(rejectedAdmin.IsSuccess);

        // Atomic create with role + direct permission grant
        var createdUser = await userService.AddUserAsync(new AddUserDto
        {
            FirstName = "Sara",
            LastName = "Moradi",
            Email = "sara@example.com",
            PhoneNumber = "09124445566",
            RoleIds = new List<int> { createdRole.Id },
            IsAdmin = true,
            Permissions = new List<string> { "orders.orders.update" }
        });
        Assert.True(createdUser.IsSuccess);

        var users = (await userService.GetAllUsersAsync()).ToList();
        var sara = Assert.Single(users);
        Assert.True(sara.IsAdmin);
        Assert.Equal(new[] { "WarehouseLead" }, sara.Roles);
        Assert.Equal(new[] { "inventory.inputs.write", "inventory.stock.read", "orders.orders.update" }, sara.Permissions);
    }

    [Fact]
    public async Task UserController_EnforcesPermissionsAndDelegationBounds_AndRejectsIsAdminWithZeroGrants()
    {
        var currentUser = CreateCurrentUser("limited-admin");
        var roleService = new RoleService(_unitOfWork, _mapper, currentUser);
        var userService = new UserService(_unitOfWork, _mapper, _passwordHasher, currentUser, _jwtTokenGenerator, _jwtOptions);
        var userRoleService = new UserRoleService(_unitOfWork, _mapper);
        var addressService = new UserAddressService(_unitOfWork, _mapper);
        var controller = new UserController(currentUser, userService, roleService, userRoleService, addressService);

        // Verify [Authorize] protects UserController
        Assert.NotNull(typeof(UserController).GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true).FirstOrDefault());

        // Seed limited-admin user + high-privilege role in DB
        var financeRole = await roleService.AddRoleAsync(new RoleDto
        {
            Name = "FinanceLead",
            Permissions = new List<string> { "finance.payroll.delete" }
        });

        await _dbContext.Users.AddRangeAsync(
            new User
            {
                Id = "zero-perm-admin",
                Username = "09120000001",
                PhoneNumber = "09120000001",
                PasswordHash = "h",
                IsActive = true,
                IsAdmin = true, // IsAdmin alone grants NOTHING!
                RefreshToken = string.Empty,
                ProfilePictureUrl = string.Empty
            },
            new User
            {
                Id = "limited-admin",
                Username = "09120000002",
                PhoneNumber = "09120000002",
                PasswordHash = "h",
                IsActive = true,
                IsAdmin = true,
                RefreshToken = string.Empty,
                ProfilePictureUrl = string.Empty,
                UserPermissions = new List<UserPermission>
                {
                    new() { UserId = "limited-admin", PermissionKey = PermissionCatalog.UsersRead },
                    new() { UserId = "limited-admin", PermissionKey = PermissionCatalog.UsersWrite },
                    new() { UserId = "limited-admin", PermissionKey = PermissionCatalog.RolesRead },
                    new() { UserId = "limited-admin", PermissionKey = PermissionCatalog.RolesWrite },
                    new() { UserId = "limited-admin", PermissionKey = "catalog.products.read" }
                }
            });
        await _dbContext.SaveChangesAsync();

        // 1. Actor with IsAdmin=true and zero DB grants gets 403 Forbidden
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = BuildPrincipal("zero-perm-admin")
            }
        };
        var deniedUsers = Assert.IsType<ObjectResult>(await controller.GetAllUsers());
        Assert.Equal(StatusCodes.Status403Forbidden, deniedUsers.StatusCode);

        // 2. Limited actor can create role within own permissions
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = BuildPrincipal("limited-admin")
            }
        };
        var okRole = await controller.AddRole(new RoleDto
        {
            Name = "CatalogViewer",
            Permissions = new List<string> { "catalog.products.read" }
        });
        var createdAt = Assert.IsType<CreatedAtActionResult>(okRole);
        Assert.Equal(StatusCodes.Status201Created, createdAt.StatusCode ?? StatusCodes.Status201Created);

        // 3. Limited actor CANNOT create role exceeding own delegable permissions (403)
        var escalatedRole = Assert.IsType<ObjectResult>(await controller.AddRole(new RoleDto
        {
            Name = "PayrollAdmin",
            Permissions = new List<string> { "finance.payroll.delete" }
        }));
        Assert.Equal(StatusCodes.Status403Forbidden, escalatedRole.StatusCode);

        // 4. Limited actor CANNOT assign a role whose permissions exceed own delegable permissions (403)
        var escalatedUserViaRole = Assert.IsType<ObjectResult>(await controller.AddUser(new AddUserDto
        {
            FirstName = "Esc",
            LastName = "User",
            Email = "esc@example.com",
            PhoneNumber = "09129998877",
            RoleIds = new List<int> { financeRole.Id },
            IsAdmin = false,
            Permissions = new List<string>()
        }));
        Assert.Equal(StatusCodes.Status403Forbidden, escalatedUserViaRole.StatusCode);

        // 5. Invalid key returns 400 BadRequest
        var invalidKeyRes = Assert.IsType<BadRequestObjectResult>(await controller.AddRole(new RoleDto
        {
            Name = "Broken",
            Permissions = new List<string> { "all" }
        }));
        Assert.Equal(StatusCodes.Status400BadRequest, invalidKeyRes.StatusCode);
    }

    [Fact]
    public void ProgramRoutingConfiguration_ConfiguresLowercaseUrlsAndPreservesQueryStringCase()
    {
        var services = new ServiceCollection();
        services.AddRouting(options =>
        {
            options.LowercaseUrls = true;
            options.LowercaseQueryStrings = false;
        });

        using var provider = services.BuildServiceProvider();
        var routeOptions = provider.GetRequiredService<IOptions<RouteOptions>>().Value;

        Assert.True(routeOptions.LowercaseUrls);
        Assert.False(routeOptions.LowercaseQueryStrings);

        // Verify Program.cs itself configures AddRouting with LowercaseUrls = true
        var programPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "External", "Presentation", "Program.cs"));
        if (!File.Exists(programPath))
        {
            programPath = @"c:\Users\Salar\Documents\Business\market\RetailEcommerce\src\External\Presentation\Program.cs";
        }
        var programSource = File.ReadAllText(programPath);
        Assert.Contains("options.LowercaseUrls = true;", programSource);
        Assert.Contains("options.LowercaseQueryStrings = false;", programSource);
    }

    private static ClaimsPrincipal BuildPrincipal(string userId, params string[] permissions)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId) };
        foreach (var p in permissions)
            claims.Add(new Claim("permission", p));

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
