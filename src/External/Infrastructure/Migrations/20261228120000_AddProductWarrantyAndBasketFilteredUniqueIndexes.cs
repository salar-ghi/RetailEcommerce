using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class AddProductWarrantyAndBasketFilteredUniqueIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Baskets_OwnerId",
            table: "Baskets");

        migrationBuilder.DropIndex(
            name: "IX_BasketItems_BasketId_ProductId",
            table: "BasketItems");

        migrationBuilder.AddColumn<int>(
            name: "WarrantyDurationMonths",
            table: "Products",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "WarrantyName",
            table: "Products",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Baskets_OwnerId",
            table: "Baskets",
            column: "OwnerId",
            unique: true,
            filter: "[IsDeleted] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_BasketItems_BasketId_ProductId",
            table: "BasketItems",
            columns: new[] { "BasketId", "ProductId" },
            unique: true,
            filter: "[IsDeleted] = 0");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Baskets_OwnerId",
            table: "Baskets");

        migrationBuilder.DropIndex(
            name: "IX_BasketItems_BasketId_ProductId",
            table: "BasketItems");

        migrationBuilder.DropColumn(
            name: "WarrantyDurationMonths",
            table: "Products");

        migrationBuilder.DropColumn(
            name: "WarrantyName",
            table: "Products");

        migrationBuilder.CreateIndex(
            name: "IX_Baskets_OwnerId",
            table: "Baskets",
            column: "OwnerId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BasketItems_BasketId_ProductId",
            table: "BasketItems",
            columns: new[] { "BasketId", "ProductId" },
            unique: true);
    }
}
