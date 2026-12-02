using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261202154500_AddRoleAndUserPermissions : Migration
{
    private static readonly string[] SeedAdminCatalogKeys =
    {
        "dashboard.overview.read", "dashboard.overview.write", "dashboard.overview.update", "dashboard.overview.delete",
        "dashboard.analytics.read", "dashboard.analytics.write", "dashboard.analytics.update", "dashboard.analytics.delete",
        "dashboard.behavior.read", "dashboard.behavior.write", "dashboard.behavior.update", "dashboard.behavior.delete",
        "catalog.products.read", "catalog.products.write", "catalog.products.update", "catalog.products.delete",
        "catalog.categories.read", "catalog.categories.write", "catalog.categories.update", "catalog.categories.delete",
        "catalog.brands.read", "catalog.brands.write", "catalog.brands.update", "catalog.brands.delete",
        "catalog.tags.read", "catalog.tags.write", "catalog.tags.update", "catalog.tags.delete",
        "orders.orders.read", "orders.orders.write", "orders.orders.update", "orders.orders.delete",
        "orders.returns.read", "orders.returns.write", "orders.returns.update", "orders.returns.delete",
        "orders.analytics.read", "orders.analytics.write", "orders.analytics.update", "orders.analytics.delete",
        "inventory.stock.read", "inventory.stock.write", "inventory.stock.update", "inventory.stock.delete",
        "inventory.storage.read", "inventory.storage.write", "inventory.storage.update", "inventory.storage.delete",
        "inventory.inputs.read", "inventory.inputs.write", "inventory.inputs.update", "inventory.inputs.delete",
        "users.users.read", "users.users.write", "users.users.update", "users.users.delete",
        "users.roles.read", "users.roles.write", "users.roles.update", "users.roles.delete",
        "users.segments.read", "users.segments.write", "users.segments.update", "users.segments.delete",
        "users.baskets.read", "users.baskets.write", "users.baskets.update", "users.baskets.delete",
        "users.behavior.read", "users.behavior.write", "users.behavior.update", "users.behavior.delete",
        "suppliers.suppliers.read", "suppliers.suppliers.write", "suppliers.suppliers.update", "suppliers.suppliers.delete",
        "marketing.promotions.read", "marketing.promotions.write", "marketing.promotions.update", "marketing.promotions.delete",
        "marketing.banners.read", "marketing.banners.write", "marketing.banners.update", "marketing.banners.delete",
        "finance.overview.read", "finance.overview.write", "finance.overview.update", "finance.overview.delete",
        "finance.transactions.read", "finance.transactions.write", "finance.transactions.update", "finance.transactions.delete",
        "finance.approvals.read", "finance.approvals.write", "finance.approvals.update", "finance.approvals.delete",
        "finance.bills.read", "finance.bills.write", "finance.bills.update", "finance.bills.delete",
        "finance.payroll.read", "finance.payroll.write", "finance.payroll.update", "finance.payroll.delete",
        "finance.branches.read", "finance.branches.write", "finance.branches.update", "finance.branches.delete",
        "finance.reports.read", "finance.reports.write", "finance.reports.update", "finance.reports.delete",
        "communications.notifications.read", "communications.notifications.write", "communications.notifications.update", "communications.notifications.delete",
        "communications.messages.read", "communications.messages.write", "communications.messages.update", "communications.messages.delete",
        "communications.settings.read", "communications.settings.write", "communications.settings.update", "communications.settings.delete",
        "settings.settings.read", "settings.settings.write", "settings.settings.update", "settings.settings.delete"
    };

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsAdmin",
            table: "Users",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "RolePermissions",
            columns: table => new
            {
                RoleId = table.Column<int>(type: "int", nullable: false),
                PermissionKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                GrantedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                GrantedBy = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RolePermissions", x => new { x.RoleId, x.PermissionKey });
                table.ForeignKey(
                    name: "FK_RolePermissions_Roles_RoleId",
                    column: x => x.RoleId,
                    principalTable: "Roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserPermissions",
            columns: table => new
            {
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                PermissionKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                GrantedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                GrantedBy = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserPermissions", x => new { x.UserId, x.PermissionKey });
                table.ForeignKey(
                    name: "FK_UserPermissions_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RolePermissions_PermissionKey",
            table: "RolePermissions",
            column: "PermissionKey");

        migrationBuilder.CreateIndex(
            name: "IX_UserPermissions_PermissionKey",
            table: "UserPermissions",
            column: "PermissionKey");

        // Backfill explicit catalog grants for pre-existing legacy Manager/Admin/Developer roles on SQL Server
        // so upgraded deployments do not lose grant-management access during migration.
        if (ActiveProvider == "Microsoft.EntityFrameworkCore.SqlServer")
        {
            var values = string.Join(",\r\n", SeedAdminCatalogKeys.Select(k => $"(N'{k}')"));
            migrationBuilder.Sql($@"
INSERT INTO dbo.RolePermissions (RoleId, PermissionKey, GrantedAtUtc, GrantedBy)
SELECT r.Id, p.PermissionKey, SYSUTCDATETIME(), N'migration-seed'
FROM dbo.Roles r
CROSS JOIN (VALUES
{values}
) AS p(PermissionKey)
WHERE r.IsDeleted = 0
  AND r.Name IN (N'Admin', N'Manager', N'Developer')
  AND NOT EXISTS (
      SELECT 1 FROM dbo.RolePermissions rp
      WHERE rp.RoleId = r.Id AND rp.PermissionKey = p.PermissionKey
  );

UPDATE u
SET u.IsAdmin = 1
FROM dbo.Users u
WHERE u.IsDeleted = 0
  AND EXISTS (
      SELECT 1
      FROM dbo.UserRoles ur
      INNER JOIN dbo.Roles r ON r.Id = ur.RoleId
      WHERE ur.UserId = u.Id
        AND ur.IsDeleted = 0
        AND r.IsDeleted = 0
        AND r.Name IN (N'Admin', N'Manager', N'Developer')
  );");
        }
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RolePermissions");

        migrationBuilder.DropTable(
            name: "UserPermissions");

        migrationBuilder.DropColumn(
            name: "IsAdmin",
            table: "Users");
    }
}
