using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class AddRemoteDbPerformanceIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Products_IsDeleted_IsActive_CategoryId_CreatedTime",
            table: "Products",
            columns: new[] { "IsDeleted", "IsActive", "CategoryId", "CreatedTime" },
            descending: new[] { false, false, false, true });

        migrationBuilder.CreateIndex(
            name: "IX_Products_IsDeleted_IsActive_BrandId",
            table: "Products",
            columns: new[] { "IsDeleted", "IsActive", "BrandId" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductImages_ProductId_IsDeleted_IsPrimary",
            table: "ProductImages",
            columns: new[] { "ProductId", "IsDeleted", "IsPrimary" },
            descending: new[] { false, false, true });

        migrationBuilder.CreateIndex(
            name: "IX_ProductContentBlocks_ProductId_IsDeleted_SortOrder",
            table: "ProductContentBlocks",
            columns: new[] { "ProductId", "IsDeleted", "SortOrder" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributeValues_ProductId_IsDeleted",
            table: "ProductAttributeValues",
            columns: new[] { "ProductId", "IsDeleted" });

        migrationBuilder.CreateIndex(
            name: "IX_InventoryBatch_ProductId_IsDeleted_EffectiveDate",
            table: "InventoryBatch",
            columns: new[] { "ProductId", "IsDeleted", "EffectiveDate" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_ProductId_IsDeleted_Quantity",
            table: "ProductStocks",
            columns: new[] { "ProductId", "IsDeleted", "Quantity" });

        migrationBuilder.DropIndex(
            name: "IX_InventoryBatch_ProductId",
            table: "InventoryBatch");

        migrationBuilder.DropIndex(
            name: "IX_ProductStocks_ProductId",
            table: "ProductStocks");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_IsDeleted_CreatedTime",
            table: "Orders",
            columns: new[] { "IsDeleted", "CreatedTime" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_IsDeleted_Status_CreatedTime",
            table: "Orders",
            columns: new[] { "IsDeleted", "Status", "CreatedTime" },
            descending: new[] { false, false, true });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Products_IsDeleted_IsActive_CategoryId_CreatedTime",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_Products_IsDeleted_IsActive_BrandId",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_ProductImages_ProductId_IsDeleted_IsPrimary",
            table: "ProductImages");

        migrationBuilder.DropIndex(
            name: "IX_ProductContentBlocks_ProductId_IsDeleted_SortOrder",
            table: "ProductContentBlocks");

        migrationBuilder.DropIndex(
            name: "IX_ProductAttributeValues_ProductId_IsDeleted",
            table: "ProductAttributeValues");

        migrationBuilder.CreateIndex(
            name: "IX_InventoryBatch_ProductId",
            table: "InventoryBatch",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_ProductId",
            table: "ProductStocks",
            column: "ProductId");

        migrationBuilder.DropIndex(
            name: "IX_InventoryBatch_ProductId_IsDeleted_EffectiveDate",
            table: "InventoryBatch");

        migrationBuilder.DropIndex(
            name: "IX_ProductStocks_ProductId_IsDeleted_Quantity",
            table: "ProductStocks");

        migrationBuilder.DropIndex(
            name: "IX_Orders_IsDeleted_CreatedTime",
            table: "Orders");

        migrationBuilder.DropIndex(
            name: "IX_Orders_IsDeleted_Status_CreatedTime",
            table: "Orders");
    }
}
