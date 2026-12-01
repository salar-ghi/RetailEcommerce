using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261129140000_AddPerformanceIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Products_CategoryId_Status_CreatedTime",
            table: "Products",
            columns: new[] { "CategoryId", "Status", "CreatedTime" },
            descending: new[] { false, false, true });

        migrationBuilder.CreateIndex(
            name: "IX_ProductImages_ProductId_IsPrimary",
            table: "ProductImages",
            columns: new[] { "ProductId", "IsPrimary" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributeValues_ProductId",
            table: "ProductAttributeValues",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_Banners_IsActive_Priority",
            table: "Banners",
            columns: new[] { "IsActive", "Priority" });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerId_CreatedTime",
            table: "Orders",
            columns: new[] { "CustomerId", "CreatedTime" },
            descending: new[] { false, true });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Products_CategoryId_Status_CreatedTime",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_ProductImages_ProductId_IsPrimary",
            table: "ProductImages");

        migrationBuilder.DropIndex(
            name: "IX_ProductAttributeValues_ProductId",
            table: "ProductAttributeValues");

        migrationBuilder.DropIndex(
            name: "IX_Banners_IsActive_Priority",
            table: "Banners");

        migrationBuilder.DropIndex(
            name: "IX_Orders_CustomerId_CreatedTime",
            table: "Orders");
    }
}
