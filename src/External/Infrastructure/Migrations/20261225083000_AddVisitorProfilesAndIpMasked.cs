using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class AddVisitorProfilesAndIpMasked : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "IpMasked",
            table: "UserActivities",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "VisitorProfiles",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AnonymousId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                LinkedUserId = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                FirstSeenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                LastSeenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                LastIpAddress = table.Column<string>(type: "nvarchar(45)", maxLength: 45, nullable: true),
                LastIpMasked = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                LastDeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                LastUserAgentFamily = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                LastViewport = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                LastLanguage = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                LastTimezone = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                FirstReferrer = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                FirstLandingPath = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                LastPath = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                FirstUtmSource = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                FirstUtmMedium = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                FirstUtmCampaign = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                LastUtmSource = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                LastUtmCampaign = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                TotalSessions = table.Column<int>(type: "int", nullable: false),
                TotalEvents = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_VisitorProfiles", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "UX_VisitorProfiles_AnonymousId",
            table: "VisitorProfiles",
            column: "AnonymousId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_VisitorProfiles_LinkedUserId",
            table: "VisitorProfiles",
            column: "LinkedUserId");

        migrationBuilder.CreateIndex(
            name: "IX_VisitorProfiles_LastSeenAtUtc",
            table: "VisitorProfiles",
            column: "LastSeenAtUtc");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "VisitorProfiles");

        migrationBuilder.DropColumn(
            name: "IpMasked",
            table: "UserActivities");
    }
}
