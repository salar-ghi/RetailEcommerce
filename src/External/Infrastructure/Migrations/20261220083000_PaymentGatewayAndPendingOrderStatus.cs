using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class PaymentGatewayAndPendingOrderStatus : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Provider",
            table: "Payments",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "Authority",
            table: "Payments",
            type: "nvarchar(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RefId",
            table: "Payments",
            type: "nvarchar(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CardPanMasked",
            table: "Payments",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "GatewayFee",
            table: "Payments",
            type: "decimal(18,2)",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "ExpiresAt",
            table: "Payments",
            type: "datetime2",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "VerifiedAt",
            table: "Payments",
            type: "datetime2",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Payments_Authority",
            table: "Payments",
            column: "Authority",
            unique: true,
            filter: "[Authority] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Payments_Status_ExpiresAt",
            table: "Payments",
            columns: new[] { "Status", "ExpiresAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Payments_Authority",
            table: "Payments");

        migrationBuilder.DropIndex(
            name: "IX_Payments_Status_ExpiresAt",
            table: "Payments");

        migrationBuilder.DropColumn(
            name: "Provider",
            table: "Payments");

        migrationBuilder.DropColumn(
            name: "Authority",
            table: "Payments");

        migrationBuilder.DropColumn(
            name: "RefId",
            table: "Payments");

        migrationBuilder.DropColumn(
            name: "CardPanMasked",
            table: "Payments");

        migrationBuilder.DropColumn(
            name: "GatewayFee",
            table: "Payments");

        migrationBuilder.DropColumn(
            name: "ExpiresAt",
            table: "Payments");

        migrationBuilder.DropColumn(
            name: "VerifiedAt",
            table: "Payments");
    }
}
