using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261202120000_AddBehaviorRollupExtensionsAndGoals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "FrictionEvents",
            table: "DailyFunnelMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Step0Sessions",
            table: "DailyFunnelMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Step1Sessions",
            table: "DailyFunnelMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Step2Sessions",
            table: "DailyFunnelMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Step3Sessions",
            table: "DailyFunnelMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "CategoryName",
            table: "DailyProductMetrics",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CoverImage",
            table: "DailyProductMetrics",
            type: "nvarchar(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "HasIntroduction",
            table: "DailyProductMetrics",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "InStock",
            table: "DailyProductMetrics",
            type: "bit",
            nullable: false,
            defaultValue: true);

        migrationBuilder.AddColumn<int>(
            name: "OosVariantSelectCount",
            table: "DailyProductMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "PricingStrategy",
            table: "DailyProductMetrics",
            type: "nvarchar(30)",
            maxLength: 30,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ProductName",
            table: "DailyProductMetrics",
            type: "nvarchar(300)",
            maxLength: 300,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "UnitPrice",
            table: "DailyProductMetrics",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "AttributedOrders",
            table: "DailyBannerMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<decimal>(
            name: "AttributedRevenue",
            table: "DailyBannerMetrics",
            type: "decimal(18,2)",
            precision: 18,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<string>(
            name: "BannerName",
            table: "DailyBannerMetrics",
            type: "nvarchar(300)",
            maxLength: 300,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "BehaviorGoals",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                MetricKey = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                TargetValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Unit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Direction = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Range = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                TeamOwner = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                UserId = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                CreatedByUserId = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BehaviorGoals", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyCheckoutFrictionMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                Step = table.Column<int>(type: "int", nullable: false),
                StepLabel = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                InvalidField = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                ErrorCount = table.Column<int>(type: "int", nullable: false),
                AffectedSessions = table.Column<int>(type: "int", nullable: false),
                TopReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyCheckoutFrictionMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyCheckoutStepMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                Step = table.Column<int>(type: "int", nullable: false),
                StepName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                DistinctSessions = table.Column<int>(type: "int", nullable: false),
                EventCount = table.Column<int>(type: "int", nullable: false),
                TotalValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyCheckoutStepMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyFilterGapMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                CategorySlug = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                Brands = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                AttrKeys = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                FilterSignature = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                FilterCount = table.Column<int>(type: "int", nullable: false),
                ZeroResultCount = table.Column<int>(type: "int", nullable: false),
                UniqueSessions = table.Column<int>(type: "int", nullable: false),
                LastSeenAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyFilterGapMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyPricingStrategyMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                PricingStrategy = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                Views = table.Column<int>(type: "int", nullable: false),
                AddToCartCount = table.Column<int>(type: "int", nullable: false),
                PurchaseCount = table.Column<int>(type: "int", nullable: false),
                PurchaseRevenue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyPricingStrategyMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyPromoMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                Code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Attempts = table.Column<int>(type: "int", nullable: false),
                SuccessCount = table.Column<int>(type: "int", nullable: false),
                FailCount = table.Column<int>(type: "int", nullable: false),
                TopFailReason = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                AttributedRevenue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyPromoMetrics", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DailyUserMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                VisitorKey = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                UserId = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                AnonymousId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                IsAnonymous = table.Column<bool>(type: "bit", nullable: false),
                SessionCount = table.Column<int>(type: "int", nullable: false),
                TotalEvents = table.Column<int>(type: "int", nullable: false),
                ProductImpressions = table.Column<int>(type: "int", nullable: false),
                ProductViews = table.Column<int>(type: "int", nullable: false),
                AddToCartCount = table.Column<int>(type: "int", nullable: false),
                CheckoutStartCount = table.Column<int>(type: "int", nullable: false),
                PurchaseCount = table.Column<int>(type: "int", nullable: false),
                TotalRevenue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                ZeroResultSearches = table.Column<int>(type: "int", nullable: false),
                CheckoutFrictionCount = table.Column<int>(type: "int", nullable: false),
                PromoAttempts = table.Column<int>(type: "int", nullable: false),
                PrimaryDevice = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                LastUtmSource = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                LastUtmCampaign = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                LastActiveAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                LcpSumMs = table.Column<double>(type: "float", nullable: false),
                LcpSampleCount = table.Column<int>(type: "int", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyUserMetrics", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BehaviorGoals_UserId_CreatedAt",
            table: "BehaviorGoals",
            columns: new[] { "UserId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "UX_DailyCheckoutFrictionMetrics_Date_Step_Field_Device",
            table: "DailyCheckoutFrictionMetrics",
            columns: new[] { "MetricDateUtc", "Step", "InvalidField", "DeviceType" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyCheckoutStepMetrics_Date_Step_Device",
            table: "DailyCheckoutStepMetrics",
            columns: new[] { "MetricDateUtc", "Step", "DeviceType" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyFilterGapMetrics_Date_Category_Brands_Attrs",
            table: "DailyFilterGapMetrics",
            columns: new[] { "MetricDateUtc", "CategorySlug", "Brands", "AttrKeys" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyPricingStrategyMetrics_Date_Strategy",
            table: "DailyPricingStrategyMetrics",
            columns: new[] { "MetricDateUtc", "PricingStrategy" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyPromoMetrics_Date_Code",
            table: "DailyPromoMetrics",
            columns: new[] { "MetricDateUtc", "Code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DailyUserMetrics_Date_Anon_LastActive",
            table: "DailyUserMetrics",
            columns: new[] { "MetricDateUtc", "IsAnonymous", "LastActiveAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_DailyUserMetrics_UserId_Date",
            table: "DailyUserMetrics",
            columns: new[] { "UserId", "MetricDateUtc" });

        migrationBuilder.CreateIndex(
            name: "UX_DailyUserMetrics_Date_VisitorKey",
            table: "DailyUserMetrics",
            columns: new[] { "MetricDateUtc", "VisitorKey" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "BehaviorGoals");
        migrationBuilder.DropTable(name: "DailyCheckoutFrictionMetrics");
        migrationBuilder.DropTable(name: "DailyCheckoutStepMetrics");
        migrationBuilder.DropTable(name: "DailyFilterGapMetrics");
        migrationBuilder.DropTable(name: "DailyPricingStrategyMetrics");
        migrationBuilder.DropTable(name: "DailyPromoMetrics");
        migrationBuilder.DropTable(name: "DailyUserMetrics");

        migrationBuilder.DropColumn(name: "FrictionEvents", table: "DailyFunnelMetrics");
        migrationBuilder.DropColumn(name: "Step0Sessions", table: "DailyFunnelMetrics");
        migrationBuilder.DropColumn(name: "Step1Sessions", table: "DailyFunnelMetrics");
        migrationBuilder.DropColumn(name: "Step2Sessions", table: "DailyFunnelMetrics");
        migrationBuilder.DropColumn(name: "Step3Sessions", table: "DailyFunnelMetrics");

        migrationBuilder.DropColumn(name: "CategoryName", table: "DailyProductMetrics");
        migrationBuilder.DropColumn(name: "CoverImage", table: "DailyProductMetrics");
        migrationBuilder.DropColumn(name: "HasIntroduction", table: "DailyProductMetrics");
        migrationBuilder.DropColumn(name: "InStock", table: "DailyProductMetrics");
        migrationBuilder.DropColumn(name: "OosVariantSelectCount", table: "DailyProductMetrics");
        migrationBuilder.DropColumn(name: "PricingStrategy", table: "DailyProductMetrics");
        migrationBuilder.DropColumn(name: "ProductName", table: "DailyProductMetrics");
        migrationBuilder.DropColumn(name: "UnitPrice", table: "DailyProductMetrics");

        migrationBuilder.DropColumn(name: "AttributedOrders", table: "DailyBannerMetrics");
        migrationBuilder.DropColumn(name: "AttributedRevenue", table: "DailyBannerMetrics");
        migrationBuilder.DropColumn(name: "BannerName", table: "DailyBannerMetrics");
    }
}
