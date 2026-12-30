using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class AddBrandCatalogAndBatchLookupIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Products_IsDeleted_IsActive_BrandId_CreatedTime",
            table: "Products",
            columns: new[] { "IsDeleted", "IsActive", "BrandId", "CreatedTime" },
            descending: new[] { false, false, false, true });

        migrationBuilder.CreateIndex(
            name: "IX_InventoryBatch_ProductId_IsDeleted",
            table: "InventoryBatch",
            columns: new[] { "ProductId", "IsDeleted" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Products_IsDeleted_IsActive_BrandId_CreatedTime",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_InventoryBatch_ProductId_IsDeleted",
            table: "InventoryBatch");
    }
}
