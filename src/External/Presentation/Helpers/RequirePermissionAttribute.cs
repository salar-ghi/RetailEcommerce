using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace Presentation.Helpers;

/// <summary>
/// Declarative authorization filter enforcing explicit module.feature.action permissions
/// from <see cref="PermissionCatalog"/> via <see cref="PermissionAuthorizationHelper"/>.
/// Role names / IsAdmin alone never grant implicit access.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequirePermissionAttribute : Attribute, IAsyncAuthorizationFilter
{
    public string[] AcceptedPermissions { get; }

    public RequirePermissionAttribute(params string[] acceptedPermissions)
    {
        if (acceptedPermissions == null || acceptedPermissions.Length == 0)
        {
            throw new ArgumentException("At least one permission key is required.", nameof(acceptedPermissions));
        }

        AcceptedPermissions = acceptedPermissions;
    }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var httpContext = context.HttpContext;
        if (httpContext.User?.Identity?.IsAuthenticated != true)
        {
            context.Result = new ObjectResult(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status401Unauthorized,
                ErrorCode = ErrorCodes.Unauthorized,
                Message = "Authentication is required.",
                TraceId = httpContext.TraceIdentifier,
                Path = httpContext.Request.Path.ToString()
            })
            {
                StatusCode = StatusCodes.Status401Unauthorized
            };
            return;
        }

        var userService = httpContext.RequestServices.GetRequiredService<IUserService>();
        var currentUserService = httpContext.RequestServices.GetService<ICurrentUserService>();

        var claimsUserId = httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                           ?? httpContext.User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
                           ?? httpContext.User.FindFirst("sub")?.Value;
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
            effectivePermissions = httpContext.User.FindAll("permission")
                .Select(c => c.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        foreach (var accepted in AcceptedPermissions)
        {
            if (PermissionCatalog.HasPermission(effectivePermissions, accepted))
            {
                return;
            }
        }

        var missingDisplay = AcceptedPermissions.Length == 1
            ? AcceptedPermissions[0]
            : string.Join("' or '", AcceptedPermissions);

        context.Result = new ObjectResult(new ApiErrorResponse
        {
            StatusCode = StatusCodes.Status403Forbidden,
            ErrorCode = ErrorCodes.Forbidden,
            Message = $"Missing required permission '{missingDisplay}'.",
            TraceId = httpContext.TraceIdentifier,
            Path = httpContext.Request.Path.ToString()
        })
        {
            StatusCode = StatusCodes.Status403Forbidden
        };
    }
}
