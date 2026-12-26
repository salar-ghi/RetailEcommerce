using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class AddExpiredReservationCompositeIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Payments_OrderId_Status_ExpiresAt",
            table: "Payments",
            columns: new[] { "OrderId", "Status", "ExpiresAt" },
            filter: "[IsDeleted] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_Status_IsDeleted",
            table: "Orders",
            columns: new[] { "Status", "IsDeleted" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Payments_OrderId_Status_ExpiresAt",
            table: "Payments");

        migrationBuilder.DropIndex(
            name: "IX_Orders_Status_IsDeleted",
            table: "Orders");
    }
}
