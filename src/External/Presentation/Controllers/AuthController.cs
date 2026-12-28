using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class AuthController : ControllerBase
{
    private const string RefreshTokenCookieName = "refreshToken";

    private readonly IUserService _userService;
    private readonly IJwtTokenGenerator _jwtTokenGenerator;
    private readonly JwtSettings _jwtSettings;
    private readonly IIdentityStitchQueue? _identityStitchQueue;
    private readonly ILogger<AuthController>? _logger;

    public AuthController(
        IUserService userService,
        IJwtTokenGenerator jwtTokenGenerator,
        IOptions<JwtSettings>? jwtSettings = null,
        IIdentityStitchQueue? identityStitchQueue = null,
        ILogger<AuthController>? logger = null)
    {
        _userService = userService;
        _jwtTokenGenerator = jwtTokenGenerator;
        _jwtSettings = jwtSettings?.Value ?? new JwtSettings();
        _identityStitchQueue = identityStitchQueue;
        _logger = logger;
    }

    [HttpPost("signup")]
    public async Task<IActionResult> Signup(SignupDto model)
    {
        var result = await _userService.RegisterAsync(model);
        if (!result.IsSuccess)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = result.Error,
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        var anonId = ResolveAnonymousId(model.AnonymousId);
        if (!string.IsNullOrWhiteSpace(anonId) && _identityStitchQueue != null)
        {
            var createdUserId = await _userService.FindUserIdByPhoneNumberAsync(model.PhoneNumber);
            if (!string.IsNullOrWhiteSpace(createdUserId))
            {
                _identityStitchQueue.TryEnqueue(new IdentityStitchJob(anonId, createdUserId, DateTime.UtcNow));
            }
        }

        return Ok(ApiResponse<object>.Ok(new { result.Value }, "Signup completed successfully.", HttpContext.TraceIdentifier));
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login(LoginDto model)
    {
        var result = await _userService.AuthenticateAsync(model);
        if (!result.IsSuccess)
        {
            return Unauthorized(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status401Unauthorized,
                ErrorCode = ErrorCodes.Unauthorized,
                Message = result.ErrorMessage,
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        AppendRefreshTokenCookie(result.RefreshToken);
        EnqueueStitchIfPresent(model?.AnonymousId, result.User?.Id);

        return Ok(ApiResponse<object>.Ok(
            new { Token = result.JwtToken, RefreshToken = result.RefreshToken, User = result.User },
            "Login completed successfully.",
            HttpContext.TraceIdentifier));
    }

    [HttpPost("admin/login")]
    public async Task<IActionResult> AdminLogin(LoginDto model)
    {
        var result = await _userService.AuthenticateAsync(model);
        if (!result.IsSuccess)
        {
            return Unauthorized(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status401Unauthorized,
                ErrorCode = ErrorCodes.Unauthorized,
                Message = result.ErrorMessage,
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        var roles = result.User?.Roles ?? new List<string>();
        var isAdmin = result.User?.IsAdmin ?? false;
        if (!AdminPanelRoles.HasAdminPanelAccess(roles, isAdmin))
        {
            _logger?.LogWarning(
                "AdminLogin rejected with 403 for user {UserId}. IsAdmin={IsAdmin}, Roles={@Roles}",
                result.User?.Id,
                isAdmin,
                roles);

            if (!string.IsNullOrWhiteSpace(result.RefreshToken))
                await _userService.RevokeRefreshTokenAsync(result.RefreshToken);

            return StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status403Forbidden,
                ErrorCode = ErrorCodes.Forbidden,
                Message = AdminPanelRoles.AccessDeniedMessage,
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        AppendRefreshTokenCookie(result.RefreshToken);
        EnqueueStitchIfPresent(model?.AnonymousId, result.User?.Id);

        return Ok(ApiResponse<object>.Ok(
            new { Token = result.JwtToken, RefreshToken = result.RefreshToken, User = result.User },
            "Admin login completed successfully.",
            HttpContext.TraceIdentifier));
    }

    [HttpPost("admin/refresh")]
    public async Task<IActionResult> AdminRefresh([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshModel? model = null)
    {
        var refreshToken = !string.IsNullOrWhiteSpace(model?.RefreshToken)
            ? model!.RefreshToken!.Trim()
            : Request.Cookies[RefreshTokenCookieName];

        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = "Refresh token is required.",
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        var user = await _userService.ValidateRefreshTokenAsync(refreshToken);
        if (user == null)
        {
            DeleteRefreshTokenCookie();
            return Unauthorized(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status401Unauthorized,
                ErrorCode = ErrorCodes.Unauthorized,
                Message = "Invalid or expired refresh token.",
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        var currentRoles = user.UserRoles?
            .Where(ur => !ur.IsDeleted && ur.Role != null && !ur.Role.IsDeleted && !string.IsNullOrWhiteSpace(ur.Role.Name))
            .Select(ur => ur.Role.Name.Trim())
            .ToList() ?? new List<string>();

        if (!AdminPanelRoles.HasAdminPanelAccess(currentRoles, user.IsAdmin))
        {
            _logger?.LogWarning(
                "AdminRefresh rejected with 403 for user {UserId}. IsAdmin={IsAdmin}, Roles={@Roles}",
                user.Id,
                user.IsAdmin,
                currentRoles);

            await _userService.RevokeRefreshTokenAsync(refreshToken);
            DeleteRefreshTokenCookie();
            return StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status403Forbidden,
                ErrorCode = ErrorCodes.Forbidden,
                Message = AdminPanelRoles.AccessDeniedMessage,
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        var newToken = _jwtTokenGenerator.GenerateJwtToken(user);
        var newRefreshToken = await _userService.GenerateRefreshTokenAsync(user);
        AppendRefreshTokenCookie(newRefreshToken);
        EnqueueStitchIfPresent(null, user.Id);
        var userDto = _userService.MapUserDto(user);

        return Ok(ApiResponse<object>.Ok(
            new { Token = newToken, RefreshToken = newRefreshToken, User = userDto },
            "Admin session refreshed successfully.",
            HttpContext.TraceIdentifier));
    }

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshModel? model = null)
    {
        var refreshToken = !string.IsNullOrWhiteSpace(model?.RefreshToken)
            ? model!.RefreshToken!.Trim()
            : Request.Cookies[RefreshTokenCookieName];

        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = "Refresh token is required.",
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        var user = await _userService.ValidateRefreshTokenAsync(refreshToken);
        if (user == null)
        {
            DeleteRefreshTokenCookie();
            return Unauthorized(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status401Unauthorized,
                ErrorCode = ErrorCodes.Unauthorized,
                Message = "Invalid or expired refresh token.",
                TraceId = HttpContext.TraceIdentifier,
                Path = HttpContext.Request.Path
            });
        }

        var newToken = _jwtTokenGenerator.GenerateJwtToken(user);
        var newRefreshToken = await _userService.GenerateRefreshTokenAsync(user);
        AppendRefreshTokenCookie(newRefreshToken);
        EnqueueStitchIfPresent(null, user.Id);
        var userDto = _userService.MapUserDto(user);

        return Ok(ApiResponse<object>.Ok(
            new { Token = newToken, RefreshToken = newRefreshToken, User = userDto },
            "Session refreshed successfully.",
            HttpContext.TraceIdentifier));
    }

    [Authorize]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordDto? model)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)
                     ?? User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                     ?? User.FindFirstValue("sub");

        if (string.IsNullOrWhiteSpace(userId))
        {
            return Unauthorized(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status401Unauthorized,
                ErrorCode = ErrorCodes.Unauthorized,
                Message = "Authentication is required.",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }

        if (model == null)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = "درخواست تغییر رمز عبور الزامی است.",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }

        var result = await _userService.ChangePasswordAsync(userId, model);
        if (!result.IsSuccess)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = result.Error,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }

        return Ok(ApiResponse<object>.Ok(
            null,
            result.Value,
            HttpContext?.TraceIdentifier ?? string.Empty));
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RefreshModel? model = null)
    {
        var refreshToken = !string.IsNullOrWhiteSpace(model?.RefreshToken)
            ? model!.RefreshToken!.Trim()
            : Request.Cookies[RefreshTokenCookieName];

        if (!string.IsNullOrWhiteSpace(refreshToken))
            await _userService.RevokeRefreshTokenAsync(refreshToken);

        DeleteRefreshTokenCookie();
        return Ok(ApiResponse<object>.Ok(null, "Logged out successfully.", HttpContext.TraceIdentifier));
    }

    private string? ResolveAnonymousId(string? bodyAnonymousId)
    {
        var headerAnonId = Request?.Headers["X-Anonymous-Id"].FirstOrDefault();
        var candidate = !string.IsNullOrWhiteSpace(headerAnonId) ? headerAnonId : bodyAnonymousId;
        return string.IsNullOrWhiteSpace(candidate) ? null : candidate.Trim();
    }

    private void EnqueueStitchIfPresent(string? bodyAnonymousId, string? userId)
    {
        if (_identityStitchQueue == null || string.IsNullOrWhiteSpace(userId))
            return;

        var anonId = ResolveAnonymousId(bodyAnonymousId);
        if (!string.IsNullOrWhiteSpace(anonId))
        {
            _identityStitchQueue.TryEnqueue(new IdentityStitchJob(anonId, userId, DateTime.UtcNow));
        }
    }

    private CookieOptions BuildRefreshCookieOptions(DateTimeOffset? expires = null) =>
        new()
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.None,
            Path = "/",
            Expires = expires
        };

    private void AppendRefreshTokenCookie(string refreshToken)
    {
        var days = _jwtSettings.RefreshTokenExpirationDays > 0
            ? _jwtSettings.RefreshTokenExpirationDays
            : 30;

        Response.Cookies.Append(
            RefreshTokenCookieName,
            refreshToken,
            BuildRefreshCookieOptions(DateTimeOffset.UtcNow.AddDays(days)));
    }

    private void DeleteRefreshTokenCookie()
    {
        Response.Cookies.Delete(RefreshTokenCookieName, BuildRefreshCookieOptions());
    }
}
