using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations.ActivityDb;

/// <inheritdoc />
public partial class _20261206140114_ActivityInit : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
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
            name: "DailyBannerMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                BannerId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                BannerName = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                Placement = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Impressions = table.Column<int>(type: "int", nullable: false),
                Clicks = table.Column<int>(type: "int", nullable: false),
                AttributedOrders = table.Column<int>(type: "int", nullable: false),
                AttributedRevenue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                UniqueSessions = table.Column<int>(type: "int", nullable: false),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DailyBannerMetrics", x => x.Id);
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
                Step0Sessions = table.Column<int>(type: "int", nullable: false),
                Step1Sessions = table.Column<int>(type: "int", nullable: false),
                Step2Sessions = table.Column<int>(type: "int", nullable: false),
                Step3Sessions = table.Column<int>(type: "int", nullable: false),
                FrictionEvents = table.Column<int>(type: "int", nullable: false),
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
            name: "DailyProductMetrics",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                MetricDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                ProductId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ProductName = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                CategoryName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                CoverImage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                InStock = table.Column<bool>(type: "bit", nullable: false),
                HasIntroduction = table.Column<bool>(type: "bit", nullable: false),
                PricingStrategy = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                UnitPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                OosVariantSelectCount = table.Column<int>(type: "int", nullable: false),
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
            name: "UserActivities",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                EventId = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                EventType = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                UserId = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                AnonymousId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                SessionId = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                Platform = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Action = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                EntityType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                EntityId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                DeviceType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                Value = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                Quantity = table.Column<int>(type: "int", nullable: true),
                Path = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                Method = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                StatusCode = table.Column<int>(type: "int", nullable: true),
                UtmSource = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                UtmMedium = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                UtmCampaign = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                UtmContent = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                UtmTerm = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                Viewport = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                Referrer = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                IpAddress = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                IpHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                UserAgent = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                UserAgentFamily = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                ReceivedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                MetadataJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserActivities", x => x.Id);
            });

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

        migrationBuilder.CreateIndex(
            name: "IX_BehaviorGoals_UserId_CreatedAt",
            table: "BehaviorGoals",
            columns: new[] { "UserId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "UX_DailyBannerMetrics_Date_Banner_Placement_Device",
            table: "DailyBannerMetrics",
            columns: new[] { "MetricDateUtc", "BannerId", "Placement", "DeviceType" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyCampaignMetrics_Date_Utm_Device",
            table: "DailyCampaignMetrics",
            columns: new[] { "MetricDateUtc", "UtmSource", "UtmMedium", "UtmCampaign", "DeviceType" },
            unique: true);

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
            name: "UX_DailyFunnelMetrics_Date_Device_Source",
            table: "DailyFunnelMetrics",
            columns: new[] { "MetricDateUtc", "DeviceType", "UtmSource" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailyPricingStrategyMetrics_Date_Strategy",
            table: "DailyPricingStrategyMetrics",
            columns: new[] { "MetricDateUtc", "PricingStrategy" },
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
            name: "UX_DailyPromoMetrics_Date_Code",
            table: "DailyPromoMetrics",
            columns: new[] { "MetricDateUtc", "Code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "UX_DailySearchMetrics_Date_Term",
            table: "DailySearchMetrics",
            columns: new[] { "MetricDateUtc", "SearchTerm" },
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

        migrationBuilder.CreateIndex(
            name: "UX_DailyWebVitals_Date_Metric_Route_Device",
            table: "DailyWebVitals",
            columns: new[] { "MetricDateUtc", "MetricName", "RouteGroup", "DeviceType" },
            unique: true);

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

        migrationBuilder.CreateIndex(
            name: "UX_UserActivities_EventId",
            table: "UserActivities",
            column: "EventId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_UserAnonymousLinks_UserId",
            table: "UserAnonymousLinks",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "UX_UserAnonymousLinks_AnonymousId_UserId",
            table: "UserAnonymousLinks",
            columns: new[] { "AnonymousId", "UserId" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "BehaviorGoals");

        migrationBuilder.DropTable(
            name: "DailyBannerMetrics");

        migrationBuilder.DropTable(
            name: "DailyCampaignMetrics");

        migrationBuilder.DropTable(
            name: "DailyCheckoutFrictionMetrics");

        migrationBuilder.DropTable(
            name: "DailyCheckoutStepMetrics");

        migrationBuilder.DropTable(
            name: "DailyFilterGapMetrics");

        migrationBuilder.DropTable(
            name: "DailyFunnelMetrics");

        migrationBuilder.DropTable(
            name: "DailyPricingStrategyMetrics");

        migrationBuilder.DropTable(
            name: "DailyProductMetrics");

        migrationBuilder.DropTable(
            name: "DailyPromoMetrics");

        migrationBuilder.DropTable(
            name: "DailySearchMetrics");

        migrationBuilder.DropTable(
            name: "DailyUserMetrics");

        migrationBuilder.DropTable(
            name: "DailyWebVitals");

        migrationBuilder.DropTable(
            name: "UserActivities");

        migrationBuilder.DropTable(
            name: "UserAnonymousLinks");
    }
}
