using Application.Common;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Domain;
using Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Presentation.Controllers;
using Presentation.Models;
using Xunit;

namespace UnitTests;

public class AdminAuthRoleTests
{
    [Theory]
    [InlineData("Admin", true)]
    [InlineData("admin", true)]
    [InlineData("SuperAdmin", true)]
    [InlineData("Administrator", true)]
    [InlineData("Manager", true)]
    [InlineData("MANAGER", true)]
    [InlineData("Accountant", true)]
    [InlineData(" accountant ", true)]
    [InlineData("مدیر کل", true)]
    [InlineData("مدیر", true)]
    [InlineData("حسابدار", true)]
    [InlineData("Customer", false)]
    [InlineData("User", false)]
    [InlineData("Support", false)]
    [InlineData("Sales", false)]
    [InlineData("SuperUser", false)]
    public void AdminPanelRoles_HasAdminPanelAccess_MatchesExpandedAllowlist(string role, bool expected)
    {
        Assert.Equal(expected, AdminPanelRoles.HasAdminPanelAccess(new[] { role }));
    }

    [Fact]
    public void AdminPanelRoles_IsAdminFlag_GrantsAccessEvenWithoutRoleRows()
    {
        Assert.False(AdminPanelRoles.HasAdminPanelAccess(null));
        Assert.False(AdminPanelRoles.HasAdminPanelAccess(Array.Empty<string>()));
        Assert.True(AdminPanelRoles.HasAdminPanelAccess(null, isAdmin: true));
        Assert.True(AdminPanelRoles.HasAdminPanelAccess(Array.Empty<string>(), isAdmin: true));
        Assert.True(AdminPanelRoles.HasAdminPanelAccess(new[] { "Customer" }, isAdmin: true));
        Assert.True(AdminPanelRoles.HasAdminPanelAccess(new[] { "Customer", "Accountant" }));
    }

    [Fact]
    public async Task Login_AllowsCustomer_AndSetsRefreshCookie()
    {
        var userService = new Mock<IUserService>();
        userService.Setup(x => x.AuthenticateAsync(It.IsAny<LoginDto>()))
            .ReturnsAsync(AuthResult.Success("cust-jwt", "cust-rt", new UserDto
            {
                Id = "cust-1",
                Roles = new List<string> { "Customer" }
            }));

        var controller = CreateController(userService.Object, new Mock<IJwtTokenGenerator>().Object);
        var result = await controller.Login(new LoginDto { PhoneNumber = "09120000001", Password = "pw" });

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, ok.StatusCode);
        Assert.Contains("refreshToken=cust-rt", controller.Response.Headers.SetCookie.ToString());
        userService.Verify(x => x.RevokeRefreshTokenAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AdminLogin_InvalidCredentials_Returns401WithoutCookie()
    {
        var userService = new Mock<IUserService>();
        userService.Setup(x => x.AuthenticateAsync(It.IsAny<LoginDto>()))
            .ReturnsAsync(AuthResult.Failure("Invalid credentials"));

        var controller = CreateController(userService.Object, new Mock<IJwtTokenGenerator>().Object);
        var result = await controller.AdminLogin(new LoginDto { PhoneNumber = "09120000000", Password = "bad" });

        var unauth = Assert.IsType<UnauthorizedObjectResult>(result);
        var error = Assert.IsType<ApiErrorResponse>(unauth.Value);
        Assert.Equal(ErrorCodes.Unauthorized, error.ErrorCode);
        Assert.Equal(0, controller.Response.Headers.SetCookie.Count);
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("SuperAdmin")]
    [InlineData("Administrator")]
    [InlineData("manager")]
    [InlineData("Accountant")]
    [InlineData("مدیر کل")]
    [InlineData("مدیر")]
    [InlineData("حسابدار")]
    public async Task AdminLogin_AllowedRoles_Returns200AndSetsRefreshCookie(string role)
    {
        var userService = new Mock<IUserService>();
        userService.Setup(x => x.AuthenticateAsync(It.IsAny<LoginDto>()))
            .ReturnsAsync(AuthResult.Success("admin-jwt", "admin-rt", new UserDto
            {
                Id = "u-admin",
                Roles = new List<string> { role }
            }));

        var controller = CreateController(userService.Object, new Mock<IJwtTokenGenerator>().Object);
        var result = await controller.AdminLogin(new LoginDto { PhoneNumber = "09120000002", Password = "pw" });

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, ok.StatusCode);
        Assert.Contains("refreshToken=admin-rt", controller.Response.Headers.SetCookie.ToString());
        userService.Verify(x => x.RevokeRefreshTokenAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AdminLogin_And_AdminRefresh_IsAdminTrueWithoutRoleRow_Returns200()
    {
        var userService = new Mock<IUserService>();
        userService.Setup(x => x.AuthenticateAsync(It.IsAny<LoginDto>()))
            .ReturnsAsync(AuthResult.Success("admin-jwt", "admin-rt", new UserDto
            {
                Id = "u-isadmin",
                IsAdmin = true,
                Roles = new List<string>()
            }));

        var controller = CreateController(userService.Object, new Mock<IJwtTokenGenerator>().Object);
        var loginRes = Assert.IsType<OkObjectResult>(
            await controller.AdminLogin(new LoginDto { PhoneNumber = "09108592503", Password = "pw" }));
        Assert.Equal(StatusCodes.Status200OK, loginRes.StatusCode);
        userService.Verify(x => x.RevokeRefreshTokenAsync(It.IsAny<string>()), Times.Never);

        var user = BuildUser("u-isadmin", isAdmin: true);
        userService.Setup(x => x.ValidateRefreshTokenAsync("admin-rt")).ReturnsAsync(user);
        userService.Setup(x => x.GenerateRefreshTokenAsync(user)).ReturnsAsync("admin-rt-2");
        userService.Setup(x => x.MapUserDto(user)).Returns(new UserDto { Id = user.Id, IsAdmin = true });

        var jwt = new Mock<IJwtTokenGenerator>();
        jwt.Setup(x => x.GenerateJwtToken(user)).Returns("admin-jwt-2");

        controller = CreateController(userService.Object, jwt.Object);
        var refreshRes = Assert.IsType<OkObjectResult>(
            await controller.AdminRefresh(new RefreshModel { RefreshToken = "admin-rt" }));
        Assert.Equal(StatusCodes.Status200OK, refreshRes.StatusCode);
    }

    [Theory]
    [InlineData(new[] { "Customer" }, false)]
    [InlineData(new[] { "User" }, false)]
    [InlineData(new[] { "Support" }, false)]
    [InlineData(new[] { "Sales" }, false)]
    [InlineData(new string[0], false)]
    public async Task AdminLogin_DisallowedRoles_Returns403_RevokesToken_LogsWarning_AndSetsNoCookie(string[] roles, bool isAdminFlag)
    {
        var userService = new Mock<IUserService>();
        userService.Setup(x => x.AuthenticateAsync(It.IsAny<LoginDto>()))
            .ReturnsAsync(AuthResult.Success("denied-jwt", "denied-rt", new UserDto
            {
                Id = "u-denied",
                IsAdmin = isAdminFlag,
                Roles = roles.ToList()
            }));

        var capturedLogs = new List<(LogLevel Level, string Message)>();
        var logger = new CapturingLogger<AuthController>(capturedLogs);
        var controller = CreateController(userService.Object, new Mock<IJwtTokenGenerator>().Object, logger);
        var result = await controller.AdminLogin(new LoginDto { PhoneNumber = "09120000003", Password = "pw" });

        var forbidden = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        var error = Assert.IsType<ApiErrorResponse>(forbidden.Value);
        Assert.Equal(StatusCodes.Status403Forbidden, error.StatusCode);
        Assert.Equal(ErrorCodes.Forbidden, error.ErrorCode);
        Assert.Equal(AdminPanelRoles.AccessDeniedMessage, error.Message);
        Assert.Equal(0, controller.Response.Headers.SetCookie.Count);
        userService.Verify(x => x.RevokeRefreshTokenAsync("denied-rt"), Times.Once);

        var warning = Assert.Single(capturedLogs);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("u-denied", warning.Message);
        Assert.Contains("False", warning.Message);
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("SuperAdmin")]
    [InlineData("Manager")]
    [InlineData("accountant")]
    [InlineData("مدیر")]
    public async Task AdminRefresh_AllowedRole_RotatesTokens(string role)
    {
        var user = BuildUser("u-ref-ok", isAdmin: false, role);
        var userService = new Mock<IUserService>();
        userService.Setup(x => x.ValidateRefreshTokenAsync("old-rt")).ReturnsAsync(user);
        userService.Setup(x => x.GenerateRefreshTokenAsync(user)).ReturnsAsync("new-rt");
        userService.Setup(x => x.MapUserDto(user)).Returns(new UserDto { Id = user.Id, Roles = new List<string> { role } });

        var jwt = new Mock<IJwtTokenGenerator>();
        jwt.Setup(x => x.GenerateJwtToken(user)).Returns("new-jwt");

        var controller = CreateController(userService.Object, jwt.Object);
        var result = await controller.AdminRefresh(new RefreshModel { RefreshToken = "old-rt" });

        var ok = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, ok.StatusCode);
        Assert.Contains("refreshToken=new-rt", controller.Response.Headers.SetCookie.ToString());
        userService.Verify(x => x.RevokeRefreshTokenAsync(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData(new[] { "Customer" }, false)]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "Support" }, false)]
    public async Task AdminRefresh_DowngradedOrRemovedRole_Returns403_RevokesToken_LogsWarning_AndDeletesCookie(string[] roles, bool isAdminFlag)
    {
        var user = BuildUser("u-downgraded", isAdminFlag, roles);
        var userService = new Mock<IUserService>();
        userService.Setup(x => x.ValidateRefreshTokenAsync("stale-admin-rt")).ReturnsAsync(user);

        var jwt = new Mock<IJwtTokenGenerator>();
        var capturedLogs = new List<(LogLevel Level, string Message)>();
        var logger = new CapturingLogger<AuthController>(capturedLogs);
        var controller = CreateController(userService.Object, jwt.Object, logger);
        var result = await controller.AdminRefresh(new RefreshModel { RefreshToken = "stale-admin-rt" });

        var forbidden = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        var error = Assert.IsType<ApiErrorResponse>(forbidden.Value);
        Assert.Equal(ErrorCodes.Forbidden, error.ErrorCode);
        Assert.Equal(AdminPanelRoles.AccessDeniedMessage, error.Message);

        userService.Verify(x => x.RevokeRefreshTokenAsync("stale-admin-rt"), Times.Once);
        userService.Verify(x => x.GenerateRefreshTokenAsync(It.IsAny<User>()), Times.Never);
        jwt.Verify(x => x.GenerateJwtToken(It.IsAny<User>()), Times.Never);
        Assert.Contains("refreshToken=;", controller.Response.Headers.SetCookie.ToString());

        var warning = Assert.Single(capturedLogs);
        Assert.Equal(LogLevel.Warning, warning.Level);
        Assert.Contains("u-downgraded", warning.Message);
    }

    [Fact]
    public async Task AdminRefresh_MissingOrInvalidToken_Returns400And401()
    {
        var userService = new Mock<IUserService>();
        userService.Setup(x => x.ValidateRefreshTokenAsync("expired-rt")).ReturnsAsync((User)null!);

        var controller = CreateController(userService.Object, new Mock<IJwtTokenGenerator>().Object);
        Assert.IsType<BadRequestObjectResult>(await controller.AdminRefresh(null));

        var invalidResult = await controller.AdminRefresh(new RefreshModel { RefreshToken = "expired-rt" });
        Assert.IsType<UnauthorizedObjectResult>(invalidResult);
        Assert.Contains("refreshToken=;", controller.Response.Headers.SetCookie.ToString());
    }

    private static AuthController CreateController(
        IUserService userService,
        IJwtTokenGenerator jwt,
        ILogger<AuthController>? logger = null) =>
        new(userService, jwt, logger: logger)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<(LogLevel Level, string Message)> _entries;
        public CapturingLogger(List<(LogLevel Level, string Message)> entries) => _entries = entries;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => _entries.Add((logLevel, formatter(state, exception)));
    }

    private static User BuildUser(string id, bool isAdmin, params string[] roles)
    {
        var user = new User
        {
            Id = id,
            Username = id,
            IsAdmin = isAdmin,
            IsActive = true,
            UserRoles = new List<UserRole>()
        };

        for (var i = 0; i < roles.Length; i++)
        {
            user.UserRoles.Add(new UserRole
            {
                UserId = id,
                RoleId = i + 1,
                Role = new Role { Id = i + 1, Name = roles[i] }
            });
        }

        return user;
    }
}
