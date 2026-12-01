using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261201180000_UpgradeActivityIngestionAndRollups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_UserActivities_Action",
            table: "UserActivities");

        migrationBuilder.DropIndex(
            name: "IX_UserActivities_CreatedTime",
            table: "UserActivities");

        migrationBuilder.DropIndex(
            name: "IX_UserActivities_EntityType_EntityId",
            table: "UserActivities");

        migrationBuilder.DropIndex(
            name: "IX_UserActivities_Platform",
            table: "UserActivities");

        migrationBuilder.DropIndex(
            name: "IX_UserActivities_Platform_Action_CreatedTime",
            table: "UserActivities");

        migrationBuilder.DropIndex(
            name: "IX_UserActivities_SessionId",
            table: "UserActivities");

        migrationBuilder.DropIndex(
            name: "IX_UserActivities_UserId",
            table: "UserActivities");

        migrationBuilder.AddColumn<string>(
            name: "AnonymousId",
            table: "UserActivities",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "DeviceType",
            table: "UserActivities",
            type: "nvarchar(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EventId",
            table: "UserActivities",
            type: "nvarchar(40)",
            maxLength: 40,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "EventType",
            table: "UserActivities",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "IpHash",
            table: "UserActivities",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "OccurredAtUtc",
            table: "UserActivities",
            type: "datetime2",
            nullable: false,
            defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

        migrationBuilder.AddColumn<int>(
            name: "Quantity",
            table: "UserActivities",
            type: "int",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "ReceivedAtUtc",
            table: "UserActivities",
            type: "datetime2",
            nullable: false,
            defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

        migrationBuilder.AddColumn<string>(
            name: "Referrer",
            table: "UserActivities",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "UserAgentFamily",
            table: "UserActivities",
            type: "nvarchar(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "UtmCampaign",
            table: "UserActivities",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "UtmContent",
            table: "UserActivities",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "UtmMedium",
            table: "UserActivities",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "UtmSource",
            table: "UserActivities",
            type: "nvarchar(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "UtmTerm",
            table: "UserActivities",
            type: "nvarchar(150)",
            maxLength: 150,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "Value",
            table: "UserActivities",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Viewport",
            table: "UserActivities",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: true);

        // Backfill pre-existing rows before enforcing unique EventId
        migrationBuilder.Sql("""
            UPDATE [dbo].[UserActivities]
            SET
                [EventId] = CASE WHEN [EventId] = N'' THEN LOWER(CONVERT(nvarchar(40), NEWID())) ELSE [EventId] END,
                [EventType] = CASE WHEN [EventType] = N'' THEN LEFT(LOWER([Action]), 64) ELSE [EventType] END,
                [OccurredAtUtc] = CASE WHEN [OccurredAtUtc] = '0001-01-01T00:00:00' THEN [CreatedTime] ELSE [OccurredAtUtc] END,
                [ReceivedAtUtc] = CASE WHEN [ReceivedAtUtc] = '0001-01-01T00:00:00' THEN [CreatedTime] ELSE [ReceivedAtUtc] END;
            """);

        // Idempotent unique index with IGNORE_DUP_KEY = ON so SqlBulkCopy retries never double-count purchases
        migrationBuilder.Sql("""
            CREATE UNIQUE NONCLUSTERED INDEX [UX_UserActivities_EventId]
            ON [dbo].[UserActivities] ([EventId])
            WITH (IGNORE_DUP_KEY = ON);
            """);

        migrationBuilder.CreateIndex(
            name: "IX_UserActivities_AnonymousId_OccurredAtUtc",
            table: "UserActivities",
            columns: new[] { "AnonymousId", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_UserActivities_EntityType_EntityId_OccurredAtUtc",
            table: "UserActivities",
            columns: new[] { "EntityType", "EntityId", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_UserActivities_EventType_OccurredAtUtc",
            table: "UserActivities",
            columns: new[] { "EventType", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_UserActivities_OccurredAtUtc",
            table: "UserActivities",
            column: "OccurredAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_UserActivities_SessionId_OccurredAtUtc",
            table: "UserActivities",
            columns: new[] { "SessionId", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_UserActivities_UserId_OccurredAtUtc",
            table: "UserActivities",
            columns: new[] { "UserId", "OccurredAtUtc" });

        migrationBuilder.CreateTable(
            name: "UserAnonymousLinks",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AnonymousId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                UserId = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                FirstSeenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                LastSeenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserAnonymousLinks", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyFunnelMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                UtmSource = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Sessions = table.Column<int>(type: "int", nullable: false),
                PageViews = table.Column<int>(type: "int", nullable: false),
                ProductViews = table.Column<int>(type: "int", nullable: false),
                AddToCartSessions = table.Column<int>(type: "int", nullable: false),
                AddToCartEvents = table.Column<int>(type: "int", nullable: false),
                CheckoutStepSessions = table.Column<int>(type: "int", nullable: false),
                CheckoutSteps = table.Column<int>(type: "int", nullable: false),
                PurchaseSessions = table.Column<int>(type: "int", nullable: false),
                PurchaseCount = table.Column<int>(type: "int", nullable: false),
                PurchaseRevenue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyFunnelMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyProductMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                ProductId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Impressions = table.Column<int>(type: "int", nullable: false),
                Clicks = table.Column<int>(type: "int", nullable: false),
                QuickViews = table.Column<int>(type: "int", nullable: false),
                Views = table.Column<int>(type: "int", nullable: false),
                AddToCartCount = table.Column<int>(type: "int", nullable: false),
                RemoveFromCartCount = table.Column<int>(type: "int", nullable: false),
                WishlistToggles = table.Column<int>(type: "int", nullable: false),
                PurchaseCount = table.Column<int>(type: "int", nullable: false),
                PurchaseQuantity = table.Column<int>(type: "int", nullable: false),
                PurchaseRevenue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                UniqueSessions = table.Column<int>(type: "int", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyProductMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailySearchMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                SearchTerm = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                SearchCount = table.Column<int>(type: "int", nullable: false),
                ZeroResultCount = table.Column<int>(type: "int", nullable: false),
                ClickThroughCount = table.Column<int>(type: "int", nullable: false),
                UniqueSessions = table.Column<int>(type: "int", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailySearchMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyBannerMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                BannerId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Placement = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Impressions = table.Column<int>(type: "int", nullable: false),
                Clicks = table.Column<int>(type: "int", nullable: false),
                UniqueSessions = table.Column<int>(type: "int", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyBannerMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyWebVitals",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                MetricName = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                RouteGroup = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                SampleCount = table.Column<int>(type: "int", nullable: false),
                AvgValue = table.Column<double>(type: "float", nullable: false),
                P50Value = table.Column<double>(type: "float", nullable: false),
                P75Value = table.Column<double>(type: "float", nullable: false),
                P95Value = table.Column<double>(type: "float", nullable: false),
                GoodCount = table.Column<int>(type: "int", nullable: false),
                NeedsImprovementCount = table.Column<int>(type: "int", nullable: false),
                PoorCount = table.Column<int>(type: "int", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyWebVitals", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyCampaignMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                UtmSource = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                UtmMedium = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                UtmCampaign = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Sessions = table.Column<int>(type: "int", nullable: false),
                PageViews = table.Column<int>(type: "int", nullable: false),
                AddToCartCount = table.Column<int>(type: "int", nullable: false),
                CheckoutSteps = table.Column<int>(type: "int", nullable: false),
                PurchaseCount = table.Column<int>(type: "int", nullable: false),
                PurchaseRevenue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyCampaignMetrics", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_UserAnonymousLinks_UserId",
            table: "UserAnonymousLinks",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "UX_UserAnonymousLinks_AnonymousId_UserId",
            table: "UserAnonymousLinks",
            columns: new[] { "AnonymousId", "UserId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyFunnelMetrics_Date_Device_Source",
            table: "DailyFunnelMetrics",
            columns: new[] { "MetricDateUtc", "DeviceType", "UtmSource" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DailyProductMetrics_ProductId",
            table: "DailyProductMetrics",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "UX_DailyProductMetrics_Date_ProductId",
            table: "DailyProductMetrics",
            columns: new[] { "MetricDateUtc", "ProductId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailySearchMetrics_Date_Term",
            table: "DailySearchMetrics",
            columns: new[] { "MetricDateUtc", "SearchTerm" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyBannerMetrics_Date_Banner_Placement_Device",
            table: "DailyBannerMetrics",
            columns: new[] { "MetricDateUtc", "BannerId", "Placement", "DeviceType" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyWebVitals_Date_Metric_Route_Device",
            table: "DailyWebVitals",
            columns: new[] { "MetricDateUtc", "MetricName", "RouteGroup", "DeviceType" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyCampaignMetrics_Date_Utm_Device",
            table: "DailyCampaignMetrics",
            columns: new[] { "MetricDateUtc", "UtmSource", "UtmMedium", "UtmCampaign", "DeviceType" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "DailyBannerMetrics");
        migrationBuilder.DropTable(name: "DailyCampaignMetrics");
        migrationBuilder.DropTable(name: "DailyFunnelMetrics");
        migrationBuilder.DropTable(name: "DailyProductMetrics");
        migrationBuilder.DropTable(name: "DailySearchMetrics");
        migrationBuilder.DropTable(name: "DailyWebVitals");
        migrationBuilder.DropTable(name: "UserAnonymousLinks");

        migrationBuilder.DropIndex(name: "UX_UserActivities_EventId", table: "UserActivities");
        migrationBuilder.DropIndex(name: "IX_UserActivities_AnonymousId_OccurredAtUtc", table: "UserActivities");
        migrationBuilder.DropIndex(name: "IX_UserActivities_EntityType_EntityId_OccurredAtUtc", table: "UserActivities");
        migrationBuilder.DropIndex(name: "IX_UserActivities_EventType_OccurredAtUtc", table: "UserActivities");
        migrationBuilder.DropIndex(name: "IX_UserActivities_OccurredAtUtc", table: "UserActivities");
        migrationBuilder.DropIndex(name: "IX_UserActivities_SessionId_OccurredAtUtc", table: "UserActivities");
        migrationBuilder.DropIndex(name: "IX_UserActivities_UserId_OccurredAtUtc", table: "UserActivities");

        migrationBuilder.DropColumn(name: "AnonymousId", table: "UserActivities");
        migrationBuilder.DropColumn(name: "DeviceType", table: "UserActivities");
        migrationBuilder.DropColumn(name: "EventId", table: "UserActivities");
        migrationBuilder.DropColumn(name: "EventType", table: "UserActivities");
        migrationBuilder.DropColumn(name: "IpHash", table: "UserActivities");
        migrationBuilder.DropColumn(name: "OccurredAtUtc", table: "UserActivities");
        migrationBuilder.DropColumn(name: "Quantity", table: "UserActivities");
        migrationBuilder.DropColumn(name: "ReceivedAtUtc", table: "UserActivities");
        migrationBuilder.DropColumn(name: "Referrer", table: "UserActivities");
        migrationBuilder.DropColumn(name: "UserAgentFamily", table: "UserActivities");
        migrationBuilder.DropColumn(name: "UtmCampaign", table: "UserActivities");
        migrationBuilder.DropColumn(name: "UtmContent", table: "UserActivities");
        migrationBuilder.DropColumn(name: "UtmMedium", table: "UserActivities");
        migrationBuilder.DropColumn(name: "UtmSource", table: "UserActivities");
        migrationBuilder.DropColumn(name: "UtmTerm", table: "UserActivities");
        migrationBuilder.DropColumn(name: "Value", table: "UserActivities");
        migrationBuilder.DropColumn(name: "Viewport", table: "UserActivities");

        migrationBuilder.CreateIndex(name: "IX_UserActivities_Action", table: "UserActivities", column: "Action");
        migrationBuilder.CreateIndex(name: "IX_UserActivities_CreatedTime", table: "UserActivities", column: "CreatedTime");
        migrationBuilder.CreateIndex(name: "IX_UserActivities_EntityType_EntityId", table: "UserActivities", columns: new[] { "EntityType", "EntityId" });
        migrationBuilder.CreateIndex(name: "IX_UserActivities_Platform", table: "UserActivities", column: "Platform");
        migrationBuilder.CreateIndex(name: "IX_UserActivities_Platform_Action_CreatedTime", table: "UserActivities", columns: new[] { "Platform", "Action", "CreatedTime" });
        migrationBuilder.CreateIndex(name: "IX_UserActivities_SessionId", table: "UserActivities", column: "SessionId");
        migrationBuilder.CreateIndex(name: "IX_UserActivities_UserId", table: "UserActivities", column: "UserId");
    }
}
