using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class RuleBasedScopedPromotions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Channel",
            table: "Promotions",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "All");

        migrationBuilder.AddColumn<decimal>(
            name: "MaxDiscountAmount",
            table: "Promotions",
            type: "decimal(18,2)",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "PerUserMaxUsage",
            table: "Promotions",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsStackable",
            table: "Promotions",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "Priority",
            table: "Promotions",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "AppliedPromotionCode",
            table: "Orders",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "AppliedPromotionId",
            table: "Orders",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "DiscountAmount",
            table: "OrderItems",
            type: "decimal(18,2)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.CreateTable(
            name: "BrandPromotions",
            columns: table => new
            {
                BrandId = table.Column<int>(type: "int", nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BrandPromotions", x => new { x.BrandId, x.PromotionId });
                table.ForeignKey(
                    name: "FK_BrandPromotions_Brands_BrandId",
                    column: x => x.BrandId,
                    principalTable: "Brands",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BrandPromotions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserPromotions",
            columns: table => new
            {
                UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserPromotions", x => new { x.UserId, x.PromotionId });
                table.ForeignKey(
                    name: "FK_UserPromotions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_UserPromotions_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "RolePromotions",
            columns: table => new
            {
                RoleId = table.Column<int>(type: "int", nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RolePromotions", x => new { x.RoleId, x.PromotionId });
                table.ForeignKey(
                    name: "FK_RolePromotions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_RolePromotions_Roles_RoleId",
                    column: x => x.RoleId,
                    principalTable: "Roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "BranchPromotions",
            columns: table => new
            {
                BranchId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BranchPromotions", x => new { x.BranchId, x.PromotionId });
                table.ForeignKey(
                    name: "FK_BranchPromotions_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_BranchPromotions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PromotionRedemptions",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false),
                DiscountId = table.Column<int>(type: "int", nullable: false),
                OrderId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                DiscountAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                RedeemedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PromotionRedemptions", x => x.Id);
                table.ForeignKey(
                    name: "FK_PromotionRedemptions_Discounts_DiscountId",
                    column: x => x.DiscountId,
                    principalTable: "Discounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PromotionRedemptions_Orders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PromotionRedemptions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PromotionRedemptions_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BrandPromotions_PromotionId",
            table: "BrandPromotions",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_UserPromotions_PromotionId",
            table: "UserPromotions",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_RolePromotions_PromotionId",
            table: "RolePromotions",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_BranchPromotions_PromotionId",
            table: "BranchPromotions",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_PromotionRedemptions_DiscountId_UserId",
            table: "PromotionRedemptions",
            columns: new[] { "DiscountId", "UserId" });

        migrationBuilder.CreateIndex(
            name: "IX_PromotionRedemptions_OrderId_PromotionId",
            table: "PromotionRedemptions",
            columns: new[] { "OrderId", "PromotionId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PromotionRedemptions_PromotionId_UserId",
            table: "PromotionRedemptions",
            columns: new[] { "PromotionId", "UserId" });

        migrationBuilder.CreateIndex(
            name: "IX_PromotionRedemptions_UserId",
            table: "PromotionRedemptions",
            column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "BrandPromotions");
        migrationBuilder.DropTable(name: "UserPromotions");
        migrationBuilder.DropTable(name: "RolePromotions");
        migrationBuilder.DropTable(name: "BranchPromotions");
        migrationBuilder.DropTable(name: "PromotionRedemptions");

        migrationBuilder.DropColumn(name: "Channel", table: "Promotions");
        migrationBuilder.DropColumn(name: "MaxDiscountAmount", table: "Promotions");
        migrationBuilder.DropColumn(name: "PerUserMaxUsage", table: "Promotions");
        migrationBuilder.DropColumn(name: "IsStackable", table: "Promotions");
        migrationBuilder.DropColumn(name: "Priority", table: "Promotions");

        migrationBuilder.DropColumn(name: "AppliedPromotionCode", table: "Orders");
        migrationBuilder.DropColumn(name: "AppliedPromotionId", table: "Orders");
        migrationBuilder.DropColumn(name: "DiscountAmount", table: "OrderItems");
    }
}
