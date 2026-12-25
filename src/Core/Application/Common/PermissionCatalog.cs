namespace Application.Common;

/// <summary>
/// Canonical module.feature.action permission catalog aligned with store-panel/src/lib/access.ts.
/// IsAdmin alone never grants unrestricted permissions; only explicit catalog grants apply.
/// </summary>
public static class PermissionCatalog
{
    public const string UsersRead = "users.users.read";
    public const string UsersWrite = "users.users.write";
    public const string UsersUpdate = "users.users.update";
    public const string UsersDelete = "users.users.delete";
    public const string RolesRead = "users.roles.read";
    public const string RolesWrite = "users.roles.write";
    public const string RolesUpdate = "users.roles.update";
    public const string RolesDelete = "users.roles.delete";

    public const string CatalogProductsRead = "catalog.products.read";
    public const string CatalogProductsWrite = "catalog.products.write";
    public const string CatalogProductsUpdate = "catalog.products.update";
    public const string CatalogProductsDelete = "catalog.products.delete";
    public const string CatalogBrandsWrite = "catalog.brands.write";
    public const string CatalogBrandsUpdate = "catalog.brands.update";
    public const string CatalogBrandsDelete = "catalog.brands.delete";
    public const string CatalogCategoriesWrite = "catalog.categories.write";
    public const string CatalogCategoriesUpdate = "catalog.categories.update";
    public const string CatalogCategoriesDelete = "catalog.categories.delete";
    public const string CatalogTagsWrite = "catalog.tags.write";
    public const string CatalogTagsUpdate = "catalog.tags.update";
    public const string CatalogTagsDelete = "catalog.tags.delete";

    public const string MarketingBannersWrite = "marketing.banners.write";
    public const string MarketingBannersUpdate = "marketing.banners.update";
    public const string MarketingBannersDelete = "marketing.banners.delete";
    public const string MarketingPromotionsRead = "marketing.promotions.read";
    public const string MarketingPromotionsWrite = "marketing.promotions.write";
    public const string MarketingPromotionsUpdate = "marketing.promotions.update";
    public const string MarketingPromotionsDelete = "marketing.promotions.delete";

    public const string DashboardOverviewRead = "dashboard.overview.read";
    public const string DashboardAnalyticsRead = "dashboard.analytics.read";

    public const string OrdersRead = "orders.orders.read";
    public const string OrdersWrite = "orders.orders.write";
    public const string OrdersUpdate = "orders.orders.update";
    public const string OrdersDelete = "orders.orders.delete";
    public const string OrdersReturnsRead = "orders.returns.read";
    public const string OrdersReturnsWrite = "orders.returns.write";
    public const string OrdersOverridePrice = "orders.orders.override_price";

    public const string InventoryStockRead = "inventory.stock.read";
    public const string InventoryStockWrite = "inventory.stock.write";
    public const string InventoryStockUpdate = "inventory.stock.update";
    public const string InventoryStockDelete = "inventory.stock.delete";
    public const string InventoryStorageRead = "inventory.storage.read";
    public const string InventoryStorageWrite = "inventory.storage.write";
    public const string InventoryStorageUpdate = "inventory.storage.update";
    public const string InventoryStorageDelete = "inventory.storage.delete";
    public const string InventoryInputsRead = "inventory.inputs.read";
    public const string InventoryInputsWrite = "inventory.inputs.write";

    public const string FinanceOverviewRead = "finance.overview.read";
    public const string FinanceOverviewWrite = "finance.overview.write";
    public const string FinanceTransactionsRead = "finance.transactions.read";
    public const string FinanceTransactionsWrite = "finance.transactions.write";
    public const string FinanceTransactionsUpdate = "finance.transactions.update";
    public const string FinanceApprovalsRead = "finance.approvals.read";
    public const string FinanceApprovalsWrite = "finance.approvals.write";
    public const string FinanceApprovalsUpdate = "finance.approvals.update";
    public const string FinanceBillsRead = "finance.bills.read";
    public const string FinanceBillsWrite = "finance.bills.write";
    public const string FinanceBillsUpdate = "finance.bills.update";
    public const string FinancePayrollRead = "finance.payroll.read";
    public const string FinancePayrollWrite = "finance.payroll.write";
    public const string FinanceBranchesRead = "finance.branches.read";
    public const string FinanceBranchesWrite = "finance.branches.write";
    public const string FinanceBranchesUpdate = "finance.branches.update";
    public const string FinanceReportsRead = "finance.reports.read";

    public const string SuppliersRead = "suppliers.suppliers.read";
    public const string SuppliersWrite = "suppliers.suppliers.write";
    public const string SuppliersUpdate = "suppliers.suppliers.update";
    public const string SuppliersDelete = "suppliers.suppliers.delete";

    //public const string CatalogProductsRead = "catalog.products.read";
    //public const string CatalogProductsWrite = "catalog.products.write";
    //public const string CatalogProductsUpdate = "catalog.products.update";
    //public const string CatalogBrandsWrite = "catalog.brands.write";
    //public const string CatalogCategoriesWrite = "catalog.categories.write";
    //public const string MarketingBannersWrite = "marketing.banners.write";

    private static readonly string[] Actions = { "read", "write", "update", "delete" };

    private static readonly (string Module, string[] Features)[] Modules =
    {
        ("dashboard", new[] { "overview", "analytics", "behavior" }),
        ("catalog", new[] { "products", "categories", "brands", "tags" }),
        ("orders", new[] { "orders", "returns", "analytics" }),
        ("inventory", new[] { "stock", "storage", "inputs" }),
        ("users", new[] { "users", "roles", "segments", "baskets", "behavior" }),
        ("suppliers", new[] { "suppliers" }),
        ("marketing", new[] { "promotions", "banners" }),
        ("finance", new[] { "overview", "transactions", "approvals", "bills", "payroll", "branches", "reports" }),
        ("communications", new[] { "notifications", "messages", "settings" }),
        ("settings", new[] { "settings" })
    };

    private static readonly HashSet<string> ValidKeysSet = BuildValidKeysSet();
    private static readonly IReadOnlyList<string> OrderedKeys = ValidKeysSet
        .OrderBy(k => k, StringComparer.Ordinal)
        .ToArray();

    private static HashSet<string> BuildValidKeysSet()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (module, features) in Modules)
        {
            foreach (var feature in features)
            {
                foreach (var action in Actions)
                {
                    keys.Add($"{module}.{feature}.{action}");
                }
            }
        }
        keys.Add(OrdersOverridePrice);
        return keys;
    }

    public static IReadOnlySet<string> AllKeys => ValidKeysSet;

    public static IReadOnlyList<string> AllOrderedKeys => OrderedKeys;

    public static bool IsValid(string? permissionKey)
    {
        if (string.IsNullOrWhiteSpace(permissionKey))
            return false;

        return ValidKeysSet.Contains(permissionKey.Trim().ToLowerInvariant());
    }

    public static List<string> ValidateAndNormalize(IEnumerable<string>? permissions)
    {
        if (!TryValidateAndNormalize(permissions, out var normalized, out var error))
            throw new ArgumentException(error ?? "Invalid permission key.", nameof(permissions));

        return normalized;
    }

    public static bool TryValidateAndNormalize(
        IEnumerable<string>? permissions,
        out List<string> normalized,
        out string? error)
    {
        normalized = new List<string>();
        error = null;

        if (permissions == null)
            return true;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in permissions)
        {
            var candidate = raw?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(candidate) || !ValidKeysSet.Contains(candidate))
            {
                normalized.Clear();
                error = $"Invalid permission key '{raw}'. Permissions must match module.feature.action in the access catalog.";
                return false;
            }

            if (seen.Add(candidate))
                normalized.Add(candidate);
        }

        normalized.Sort(StringComparer.Ordinal);
        return true;
    }

    /// <summary>
    /// Computes effective permissions as the union of assigned roles' RolePermissions and
    /// direct UserPermissions. Legacy global action strings remain literal (never expanded),
    /// and IsAdmin never grants implicit permissions.
    /// </summary>
    public static List<string> ResolveEffectivePermissions(User? user)
    {
        if (user == null)
            return new List<string>();

        var keys = new HashSet<string>(StringComparer.Ordinal);

        if (user.UserRoles != null)
        {
            foreach (var userRole in user.UserRoles)
            {
                if (userRole == null || userRole.IsDeleted)
                    continue;
                if (userRole.Role == null || userRole.Role.IsDeleted || userRole.Role.RolePermissions == null)
                    continue;

                foreach (var rp in userRole.Role.RolePermissions)
                {
                    if (!string.IsNullOrWhiteSpace(rp?.PermissionKey))
                        keys.Add(rp.PermissionKey.Trim());
                }
            }
        }

        if (user.UserPermissions != null)
        {
            foreach (var up in user.UserPermissions)
            {
                if (!string.IsNullOrWhiteSpace(up?.PermissionKey))
                    keys.Add(up.PermissionKey.Trim());
            }
        }

        return keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    public static List<string> ResolveRolePermissions(Role? role)
    {
        if (role?.RolePermissions == null)
            return new List<string>();

        return role.RolePermissions
            .Where(rp => !string.IsNullOrWhiteSpace(rp?.PermissionKey))
            .Select(rp => rp.PermissionKey.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
    }

    public static bool HasPermission(IEnumerable<string>? actorPermissions, string requiredPermission)
    {
        if (actorPermissions == null || string.IsNullOrWhiteSpace(requiredPermission))
            return false;

        foreach (var permission in actorPermissions)
        {
            if (string.Equals(permission?.Trim(), requiredPermission, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    public static List<string> FindExcessPermissions(
        IEnumerable<string>? requestedPermissions,
        IEnumerable<string>? actorPermissions)
    {
        if (requestedPermissions == null)
            return new List<string>();

        var held = new HashSet<string>(
            (actorPermissions ?? Enumerable.Empty<string>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim()),
            StringComparer.Ordinal);

        return requestedPermissions
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Where(p => !held.Contains(p))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
    }
}
