namespace Application.Common;

/// <summary>
/// Canonical allowlist of roles permitted to sign in to and refresh sessions for
/// the admin panel (store-panel). Strictly role-based: IsAdmin alone never bypasses
/// this check unless the user explicitly holds one of these roles.
/// </summary>
public static class AdminPanelRoles
{
    public const string AccessDeniedMessage =
        "دسترسی غیرمجاز: تنها کاربران با نقش مدیر کل (Admin)، مدیر (Manager) و حسابدار (Accountant) مجاز به ورود به پنل مدیریت هستند.";

    public static readonly IReadOnlySet<string> AllowedRoles =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Admin",
            "Manager",
            "Accountant"
        };

    public static bool HasAdminPanelAccess(IEnumerable<string>? roles)
    {
        if (roles == null)
            return false;

        foreach (var role in roles)
        {
            if (!string.IsNullOrWhiteSpace(role) && AllowedRoles.Contains(role.Trim()))
                return true;
        }

        return false;
    }
}
