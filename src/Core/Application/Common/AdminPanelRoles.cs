namespace Application.Common;

/// <summary>
/// Canonical allowlist of roles permitted to sign in to and refresh sessions for
/// the admin panel (store-panel). Allows users with an explicit allowed role OR
/// <c>IsAdmin == true</c>.
/// </summary>
public static class AdminPanelRoles
{
    public const string AccessDeniedMessage =
        "دسترسی غیرمجاز: تنها کاربران با نقش مدیر کل (Admin)، مدیر (Manager) و حسابدار (Accountant) مجاز به ورود به پنل مدیریت هستند.";

    public static readonly IReadOnlySet<string> AllowedRoles =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Admin",
            "SuperAdmin",
            "Administrator",
            "Manager",
            "Accountant",
            "مدیر کل",
            "مدیر",
            "حسابدار"
        };

    public static bool HasAdminPanelAccess(IEnumerable<string>? roles) =>
        HasAdminPanelAccess(roles, isAdmin: false);

    public static bool HasAdminPanelAccess(IEnumerable<string>? roles, bool isAdmin = false)
    {
        if (isAdmin)
            return true;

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
