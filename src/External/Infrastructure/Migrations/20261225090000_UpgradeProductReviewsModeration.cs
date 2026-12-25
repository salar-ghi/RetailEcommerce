using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class UpgradeProductReviewsModeration : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "Comment",
            table: "ProductReviews",
            type: "nvarchar(1500)",
            maxLength: 1500,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(1000)",
            oldMaxLength: 1000);

        migrationBuilder.AlterColumn<bool>(
            name: "IsApproved",
            table: "ProductReviews",
            type: "bit",
            nullable: false,
            defaultValue: false,
            oldClrType: typeof(bool),
            oldType: "bit");

        migrationBuilder.AddColumn<string>(
            name: "AdminReply",
            table: "ProductReviews",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsVerifiedPurchase",
            table: "ProductReviews",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "ModeratedAtUtc",
            table: "ProductReviews",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ModeratedByUserId",
            table: "ProductReviews",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReviewerName",
            table: "ProductReviews",
            type: "nvarchar(120)",
            maxLength: 120,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "Status",
            table: "ProductReviews",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "Pending");

        migrationBuilder.AddColumn<string>(
            name: "Title",
            table: "ProductReviews",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);

        // Preserve any legacy pre-existing approved rows under the new Status column.
        migrationBuilder.Sql("UPDATE dbo.ProductReviews SET Status = N'Approved' WHERE IsApproved = 1 AND Status = N'Pending';");

        migrationBuilder.CreateIndex(
            name: "IX_ProductReviews_ProductId_Status_IsApproved_CreatedTime",
            table: "ProductReviews",
            columns: new[] { "ProductId", "Status", "IsApproved", "CreatedTime" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductReviews_Status_CreatedTime",
            table: "ProductReviews",
            columns: new[] { "Status", "CreatedTime" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ProductReviews_ProductId_Status_IsApproved_CreatedTime",
            table: "ProductReviews");

        migrationBuilder.DropIndex(
            name: "IX_ProductReviews_Status_CreatedTime",
            table: "ProductReviews");

        migrationBuilder.DropColumn(name: "AdminReply", table: "ProductReviews");
        migrationBuilder.DropColumn(name: "IsVerifiedPurchase", table: "ProductReviews");
        migrationBuilder.DropColumn(name: "ModeratedAtUtc", table: "ProductReviews");
        migrationBuilder.DropColumn(name: "ModeratedByUserId", table: "ProductReviews");
        migrationBuilder.DropColumn(name: "ReviewerName", table: "ProductReviews");
        migrationBuilder.DropColumn(name: "Status", table: "ProductReviews");
        migrationBuilder.DropColumn(name: "Title", table: "ProductReviews");

        migrationBuilder.AlterColumn<bool>(
            name: "IsApproved",
            table: "ProductReviews",
            type: "bit",
            nullable: false,
            oldClrType: typeof(bool),
            oldType: "bit",
            oldDefaultValue: false);

        migrationBuilder.AlterColumn<string>(
            name: "Comment",
            table: "ProductReviews",
            type: "nvarchar(1000)",
            maxLength: 1000,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(1500)",
            oldMaxLength: 1500);
    }
}
