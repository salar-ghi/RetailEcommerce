using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace Presentation.Helpers;

/// <summary>
/// Evaluates explicit module.feature.action permissions against the database (falling back to JWT
/// claims only when the user record is unavailable), strictly preserving the rule that IsAdmin or
/// role names never grant implicit access and legacy strings are never expanded.
/// </summary>
public static class PermissionAuthorizationHelper
{
    public static Task<IActionResult?> RequirePermissionAsync(
        ControllerBase controller,
        IUserService userService,
        ICurrentUserService? currentUserService,
        string requiredPermission) =>
        RequireAnyPermissionAsync(controller, userService, currentUserService, requiredPermission);

    public static async Task<IActionResult?> RequireAnyPermissionAsync(
        ControllerBase controller,
        IUserService userService,
        ICurrentUserService? currentUserService,
        params string[] acceptedPermissions)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(userService);

        if (controller.User?.Identity?.IsAuthenticated != true)
        {
            return BuildErrorResult(
                controller,
                StatusCodes.Status401Unauthorized,
                ErrorCodes.Unauthorized,
                "Authentication is required.");
        }

        var claimsUserId = controller.User.FindFirstValue(ClaimTypes.NameIdentifier)
                           ?? controller.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                           ?? controller.User.FindFirstValue("sub");
        var actorId = !string.IsNullOrWhiteSpace(claimsUserId)
            ? claimsUserId.Trim()
            : currentUserService?.UserId ?? string.Empty;

        IReadOnlyList<string> effectivePermissions;
        var (found, dbPermissions) = await userService.TryGetEffectivePermissionsAsync(actorId);
        if (found)
        {
            effectivePermissions = dbPermissions;
        }
        else
        {
            effectivePermissions = controller.User.FindAll("permission")
                .Select(c => c.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        foreach (var accepted in acceptedPermissions)
        {
            if (PermissionCatalog.HasPermission(effectivePermissions, accepted))
                return null;
        }

        var missingDisplay = acceptedPermissions.Length == 1
            ? acceptedPermissions[0]
            : string.Join("' or '", acceptedPermissions);

        return BuildErrorResult(
            controller,
            StatusCodes.Status403Forbidden,
            ErrorCodes.Forbidden,
            $"Missing required permission '{missingDisplay}'.");
    }

    private static ObjectResult BuildErrorResult(
        ControllerBase controller,
        int statusCode,
        string errorCode,
        string message) =>
        controller.StatusCode(statusCode, new ApiErrorResponse
        {
            StatusCode = statusCode,
            ErrorCode = errorCode,
            Message = message,
            TraceId = controller.HttpContext?.TraceIdentifier ?? string.Empty,
            Path = controller.HttpContext?.Request.Path.ToString() ?? string.Empty
        });
}
