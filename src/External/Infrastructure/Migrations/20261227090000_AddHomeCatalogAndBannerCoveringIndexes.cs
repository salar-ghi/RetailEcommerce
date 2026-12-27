using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class AddHomeCatalogAndBannerCoveringIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Products_IsActive_IsDeleted_CategoryId_CreatedTime_Id",
            table: "Products",
            columns: new[] { "IsActive", "IsDeleted", "CategoryId", "CreatedTime", "Id" },
            descending: new[] { false, false, false, true, true });

        migrationBuilder.CreateIndex(
            name: "IX_Products_IsActive_IsDeleted_Id",
            table: "Products",
            columns: new[] { "IsActive", "IsDeleted", "Id" },
            descending: new[] { false, false, true });

        migrationBuilder.CreateIndex(
            name: "IX_Products_IsActive_IsDeleted_CreatedTime_Id",
            table: "Products",
            columns: new[] { "IsActive", "IsDeleted", "CreatedTime", "Id" },
            descending: new[] { false, false, true, true });

        migrationBuilder.CreateIndex(
            name: "IX_InventoryBatch_ProductId_IsDeleted_SellingPrice_CostPrice",
            table: "InventoryBatch",
            columns: new[] { "ProductId", "IsDeleted", "SellingPrice", "CostPrice" });

        migrationBuilder.CreateIndex(
            name: "IX_InventoryBatch_IsDeleted_SellingPrice_CostPrice_ProductId",
            table: "InventoryBatch",
            columns: new[] { "IsDeleted", "SellingPrice", "CostPrice", "ProductId" },
            filter: "[IsDeleted] = 0 AND [SellingPrice] > 0");

        migrationBuilder.CreateIndex(
            name: "IX_Banners_IsActive_IsDeleted",
            table: "Banners",
            columns: new[] { "IsActive", "IsDeleted" });

        migrationBuilder.CreateIndex(
            name: "IX_BannerPlacementMap_PlacementId_BannerId",
            table: "BannerPlacementMap",
            columns: new[] { "PlacementId", "BannerId" });

        migrationBuilder.DropIndex(
            name: "IX_BannerPlacementMap_PlacementId",
            table: "BannerPlacementMap");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Products_IsActive_IsDeleted_CategoryId_CreatedTime_Id",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_Products_IsActive_IsDeleted_Id",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_Products_IsActive_IsDeleted_CreatedTime_Id",
            table: "Products");

        migrationBuilder.DropIndex(
            name: "IX_InventoryBatch_ProductId_IsDeleted_SellingPrice_CostPrice",
            table: "InventoryBatch");

        migrationBuilder.DropIndex(
            name: "IX_InventoryBatch_IsDeleted_SellingPrice_CostPrice_ProductId",
            table: "InventoryBatch");

        migrationBuilder.DropIndex(
            name: "IX_Banners_IsActive_IsDeleted",
            table: "Banners");

        migrationBuilder.CreateIndex(
            name: "IX_BannerPlacementMap_PlacementId",
            table: "BannerPlacementMap",
            column: "PlacementId");

        migrationBuilder.DropIndex(
            name: "IX_BannerPlacementMap_PlacementId_BannerId",
            table: "BannerPlacementMap");
    }
}
