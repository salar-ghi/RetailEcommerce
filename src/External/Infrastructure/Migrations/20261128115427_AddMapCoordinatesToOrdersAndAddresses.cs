using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261128115427_AddMapCoordinatesToOrdersAndAddresses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "Street",
            table: "UserAddresses",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200);

        migrationBuilder.AddColumn<string>(
            name: "FullName",
            table: "UserAddresses",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Latitude",
            table: "UserAddresses",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Longitude",
            table: "UserAddresses",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Latitude",
            table: "ShippingAddressess",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "Longitude",
            table: "ShippingAddressess",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "ShippingLatitude",
            table: "Orders",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "ShippingLongitude",
            table: "Orders",
            type: "float",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BatchCode",
            table: "OrderItems",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SerialNumber",
            table: "OrderItems",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "FullName",
            table: "UserAddresses");

        migrationBuilder.DropColumn(
            name: "Latitude",
            table: "UserAddresses");

        migrationBuilder.DropColumn(
            name: "Longitude",
            table: "UserAddresses");

        migrationBuilder.DropColumn(
            name: "Latitude",
            table: "ShippingAddressess");

        migrationBuilder.DropColumn(
            name: "Longitude",
            table: "ShippingAddressess");

        migrationBuilder.DropColumn(
            name: "ShippingLatitude",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "ShippingLongitude",
            table: "Orders");

        migrationBuilder.DropColumn(
            name: "BatchCode",
            table: "OrderItems");

        migrationBuilder.DropColumn(
            name: "SerialNumber",
            table: "OrderItems");

        migrationBuilder.AlterColumn<string>(
            name: "Street",
            table: "UserAddresses",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(500)",
            oldMaxLength: 500);
    }
}
