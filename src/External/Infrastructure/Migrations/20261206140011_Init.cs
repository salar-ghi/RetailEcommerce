using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261206140011_Init : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AccountingPeriods",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                StartsOn = table.Column<DateTime>(type: "datetime2", nullable: false),
                EndsOn = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsClosed = table.Column<bool>(type: "bit", nullable: false),
                ClosedOn = table.Column<DateTime>(type: "datetime2", nullable: true),
                ClosedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccountingPeriods", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "AttributeDefinitions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                DataType = table.Column<int>(type: "int", nullable: false),
                Unit = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                IsFilterable = table.Column<bool>(type: "bit", nullable: false),
                IsSearchable = table.Column<bool>(type: "bit", nullable: false),
                IsComparable = table.Column<bool>(type: "bit", nullable: false),
                IsRequired = table.Column<bool>(type: "bit", nullable: false),
                IsVariantAttribute = table.Column<bool>(type: "bit", nullable: false),
                SortOrder = table.Column<int>(type: "int", nullable: false),
                ValidationRegex = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                MinValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                MaxValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AttributeDefinitions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "BannerPlacement",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                RecommendedSize = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BannerPlacement", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Banners",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                ImageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                MobileImageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                AltText = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                Link = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                CallToActionText = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                Type = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                StartDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                EndDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                Size = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                Priority = table.Column<int>(type: "int", nullable: false),
                ClickCount = table.Column<int>(type: "int", nullable: false),
                ViewCount = table.Column<int>(type: "int", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Banners", x => x.Id);
            });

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
            name: "Brands",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                ImageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Brands", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Categories",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ParentId = table.Column<int>(type: "int", nullable: true),
                ParentCategoryId = table.Column<int>(type: "int", nullable: true),
                ImageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Categories", x => x.Id);
                table.ForeignKey(
                    name: "FK_Categories_Categories_ParentCategoryId",
                    column: x => x.ParentCategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "ChartOfAccounts",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Code = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Name = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                Type = table.Column<int>(type: "int", nullable: false),
                NormalBalance = table.Column<int>(type: "int", nullable: false),
                ParentAccountId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                IsPostingAllowed = table.Column<bool>(type: "bit", nullable: false),
                IsSystemAccount = table.Column<bool>(type: "bit", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ChartOfAccounts", x => x.Id);
                table.ForeignKey(
                    name: "FK_ChartOfAccounts_ChartOfAccounts_ParentAccountId",
                    column: x => x.ParentAccountId,
                    principalTable: "ChartOfAccounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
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
            name: "FinanceTenants",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Code = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                BaseCurrency = table.Column<int>(type: "int", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FinanceTenants", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "FinancialApprovalLogs",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                EntityName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                EntityId = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                ApproverUserId = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Decision = table.Column<int>(type: "int", nullable: false),
                Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                DecisionDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                AmountThreshold = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FinancialApprovalLogs", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "FinancialAuditLogs",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                EntityName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                EntityId = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Action = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                BeforeJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                AfterJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CorrelationId = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                IpAddress = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FinancialAuditLogs", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Promotions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                PromotionCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                StartDate = table.Column<DateTime>(type: "datetime", nullable: false),
                EndDate = table.Column<DateTime>(type: "datetime", nullable: false),
                IsEnabled = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                Scope = table.Column<string>(type: "nvarchar(max)", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Promotions", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Roles",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Roles", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "StorageSpaces",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Type = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Address = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                Capacity = table.Column<int>(type: "int", nullable: false),
                Used = table.Column<int>(type: "int", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StorageSpaces", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Tags",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                Color = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Tags", x => x.Id);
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

        migrationBuilder.CreateTable(
            name: "Users",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Username = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Email = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                PasswordHash = table.Column<string>(type: "nvarchar(max)", nullable: false),
                FirstName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                LastName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                PhoneNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                RefreshToken = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                RefreshTokenExpiryTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                DateOfBirth = table.Column<DateTime>(type: "datetime2", nullable: true),
                ProfilePictureUrl = table.Column<string>(type: "nvarchar(max)", maxLength: 5000, nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                TwoFactorEnabled = table.Column<bool>(type: "bit", nullable: false),
                LastLoginTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                IsEmailConfirmed = table.Column<bool>(type: "bit", nullable: false),
                IsAdmin = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Users", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Warehouse",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Code = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Location = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                StorageCapacity = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Warehouse", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "AttributeOptions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                AttributeDefinitionId = table.Column<int>(type: "int", nullable: false),
                Value = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Label = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                SortOrder = table.Column<int>(type: "int", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AttributeOptions", x => x.Id);
                table.ForeignKey(
                    name: "FK_AttributeOptions_AttributeDefinitions_AttributeDefinitionId",
                    column: x => x.AttributeDefinitionId,
                    principalTable: "AttributeDefinitions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "BannerPlacementMap",
            columns: table => new
            {
                BannerId = table.Column<int>(type: "int", nullable: false),
                PlacementId = table.Column<int>(type: "int", nullable: false),
                Id = table.Column<int>(type: "int", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BannerPlacementMap", x => new { x.BannerId, x.PlacementId });
                table.ForeignKey(
                    name: "FK_BannerPlacementMap_BannerPlacement_PlacementId",
                    column: x => x.PlacementId,
                    principalTable: "BannerPlacement",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_BannerPlacementMap_Banners_BannerId",
                    column: x => x.BannerId,
                    principalTable: "Banners",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "BrandCategories",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                BrandId = table.Column<int>(type: "int", nullable: false),
                CategoryId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BrandCategories", x => x.Id);
                table.ForeignKey(
                    name: "FK_BrandCategories_Brands_BrandId",
                    column: x => x.BrandId,
                    principalTable: "Brands",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_BrandCategories_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "CategoryAttributeDefinitions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                CategoryId = table.Column<int>(type: "int", nullable: false),
                AttributeDefinitionId = table.Column<int>(type: "int", nullable: false),
                IsRequired = table.Column<bool>(type: "bit", nullable: false),
                SortOrder = table.Column<int>(type: "int", nullable: false),
                IsVisibleOnProductPage = table.Column<bool>(type: "bit", nullable: false),
                IsFilterable = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CategoryAttributeDefinitions", x => x.Id);
                table.ForeignKey(
                    name: "FK_CategoryAttributeDefinitions_AttributeDefinitions_AttributeDefinitionId",
                    column: x => x.AttributeDefinitionId,
                    principalTable: "AttributeDefinitions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_CategoryAttributeDefinitions_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "CategoryAttributes",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Key = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Value = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                CategoryId = table.Column<int>(type: "int", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CategoryAttributes", x => x.Id);
                table.ForeignKey(
                    name: "FK_CategoryAttributes_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Products",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                Status = table.Column<int>(type: "int", nullable: true),
                Availability = table.Column<int>(type: "int", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                SpaceId = table.Column<int>(type: "int", nullable: true),
                ZoneId = table.Column<int>(type: "int", nullable: true),
                ShelfId = table.Column<int>(type: "int", nullable: true),
                StorageLocationNote = table.Column<string>(type: "nvarchar(max)", nullable: false),
                CategoryId = table.Column<int>(type: "int", nullable: false),
                BrandId = table.Column<int>(type: "int", nullable: false),
                PricingStrategy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                SalesUnitMode = table.Column<string>(type: "nvarchar(max)", nullable: true),
                SalesUnitWeightUnit = table.Column<string>(type: "nvarchar(max)", nullable: true),
                SalesUnitPricePerWeightUnit = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                SalesUnitPackWeight = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                SalesUnitPackLabel = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Products", x => x.Id);
                table.ForeignKey(
                    name: "FK_Products_Brands_BrandId",
                    column: x => x.BrandId,
                    principalTable: "Brands",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Products_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "FinanceBranches",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Code = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                Type = table.Column<int>(type: "int", nullable: false),
                City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                ManagerUserId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FinanceBranches", x => x.Id);
                table.ForeignKey(
                    name: "FK_FinanceBranches_FinanceTenants_TenantId",
                    column: x => x.TenantId,
                    principalTable: "FinanceTenants",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "CategoryPromotions",
            columns: table => new
            {
                PromotionId = table.Column<int>(type: "int", nullable: false),
                CategoryId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CategoryPromotions", x => new { x.CategoryId, x.PromotionId });
                table.ForeignKey(
                    name: "FK_CategoryPromotions_Categories_CategoryId",
                    column: x => x.CategoryId,
                    principalTable: "Categories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CategoryPromotions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Discounts",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Value = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                MaxUsage = table.Column<int>(type: "int", nullable: true),
                UsedCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                PromotionId = table.Column<int>(type: "int", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Discounts", x => x.Id);
                table.ForeignKey(
                    name: "FK_Discounts_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PromotionConditions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Type = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Value = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PromotionConditions", x => x.Id);
                table.ForeignKey(
                    name: "FK_PromotionConditions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "RolePermissions",
            columns: table => new
            {
                RoleId = table.Column<int>(type: "int", nullable: false),
                PermissionKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                GrantedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                GrantedBy = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RolePermissions", x => new { x.RoleId, x.PermissionKey });
                table.ForeignKey(
                    name: "FK_RolePermissions_Roles_RoleId",
                    column: x => x.RoleId,
                    principalTable: "Roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "StorageZones",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                SpaceId = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StorageZones", x => x.Id);
                table.ForeignKey(
                    name: "FK_StorageZones_StorageSpaces_SpaceId",
                    column: x => x.SpaceId,
                    principalTable: "StorageSpaces",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "Orders",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CustomerId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                DiscountAmount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false, defaultValue: 0m),
                Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                Source = table.Column<int>(type: "int", nullable: false),
                BasketId = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                ShippingLatitude = table.Column<double>(type: "float", nullable: true),
                ShippingLongitude = table.Column<double>(type: "float", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                PaymentDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                ShippingDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Orders", x => x.Id);
                table.ForeignKey(
                    name: "FK_Orders_Users_CustomerId",
                    column: x => x.CustomerId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Orders_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "Suppliers",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Email = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                Info = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                Phone = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                Address = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                Website = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                Status = table.Column<int>(type: "int", nullable: false),
                ApprovalDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                ApprovedByUserId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Suppliers", x => x.Id);
                table.ForeignKey(
                    name: "FK_Suppliers_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserAddresses",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                FullName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                Street = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                City = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                State = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                ZipCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Country = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Latitude = table.Column<double>(type: "float", nullable: true),
                Longitude = table.Column<double>(type: "float", nullable: true),
                IsPrimary = table.Column<bool>(type: "bit", nullable: false),
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserAddresses", x => x.Id);
                table.ForeignKey(
                    name: "FK_UserAddresses_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserPermissions",
            columns: table => new
            {
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                PermissionKey = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                GrantedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                GrantedBy = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserPermissions", x => new { x.UserId, x.PermissionKey });
                table.ForeignKey(
                    name: "FK_UserPermissions_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserProfiles",
            columns: table => new
            {
                UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                DisplayName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                JobTitle = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                Department = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                BranchName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                EmployeeCode = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: true),
                NationalCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: true),
                BirthDate = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                City = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                Address = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: true),
                EmergencyContact = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                Website = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: true),
                AvatarUrl = table.Column<string>(type: "nvarchar(max)", nullable: true),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                PreferencesJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserProfiles", x => x.UserId);
                table.ForeignKey(
                    name: "FK_UserProfiles_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "UserRoles",
            columns: table => new
            {
                RoleId = table.Column<int>(type: "int", nullable: false),
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_UserRoles", x => new { x.UserId, x.RoleId });
                table.ForeignKey(
                    name: "FK_UserRoles_Roles_RoleId",
                    column: x => x.RoleId,
                    principalTable: "Roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_UserRoles_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductAttributes",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Key = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Value = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductAttributes", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductAttributes_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductAttributeValues",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                AttributeDefinitionId = table.Column<int>(type: "int", nullable: false),
                StringValue = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                IntValue = table.Column<int>(type: "int", nullable: true),
                DecimalValue = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                BoolValue = table.Column<bool>(type: "bit", nullable: true),
                DateValue = table.Column<DateTime>(type: "datetime2", nullable: true),
                AttributeOptionId = table.Column<int>(type: "int", nullable: true),
                AttributeOptionIds = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductAttributeValues", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductAttributeValues_AttributeDefinitions_AttributeDefinitionId",
                    column: x => x.AttributeDefinitionId,
                    principalTable: "AttributeDefinitions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ProductAttributeValues_AttributeOptions_AttributeOptionId",
                    column: x => x.AttributeOptionId,
                    principalTable: "AttributeOptions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ProductAttributeValues_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductContentBlocks",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                ClientId = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                Type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                Text = table.Column<string>(type: "nvarchar(max)", maxLength: 10000, nullable: true),
                ImageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                Caption = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                SortOrder = table.Column<int>(type: "int", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductContentBlocks", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductContentBlocks_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductDimensions",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Length = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Width = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Height = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Weight = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                DimensionUnit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                WeightUnit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductDimensions", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductDimensions_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductImages",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ImageUrl = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                IsPrimary = table.Column<bool>(type: "bit", nullable: false),
                Description = table.Column<string>(type: "nvarchar(max)", maxLength: 5000, nullable: true),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductImages", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductImages_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductPromotions",
            columns: table => new
            {
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductPromotions", x => new { x.ProductId, x.PromotionId });
                table.ForeignKey(
                    name: "FK_ProductPromotions_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_ProductPromotions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductReviews",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Rating = table.Column<int>(type: "int", nullable: false),
                Comment = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                IsApproved = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductReviews", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductReviews_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ProductReviews_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductTags",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                TagId = table.Column<int>(type: "int", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductTags", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductTags_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ProductTags_Tags_TagId",
                    column: x => x.TagId,
                    principalTable: "Tags",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductUnitPrices",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Price = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Currency = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductUnitPrices", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductUnitPrices_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductVariantDefinition",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                Type = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                Required = table.Column<bool>(type: "bit", nullable: false),
                DisplayOrder = table.Column<int>(type: "int", nullable: false),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductVariantDefinition", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductVariantDefinition_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductVariants",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                SKU = table.Column<string>(type: "nvarchar(max)", nullable: false),
                VariantName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                VariantValue = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                PriceAdjustment = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductVariants", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductVariants_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "CostCenters",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                Code = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ParentCostCenterId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_CostCenters", x => x.Id);
                table.ForeignKey(
                    name: "FK_CostCenters_CostCenters_ParentCostCenterId",
                    column: x => x.ParentCostCenterId,
                    principalTable: "CostCenters",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_CostCenters_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "FinanceAccounts",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                LedgerAccountId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Type = table.Column<int>(type: "int", nullable: false),
                Currency = table.Column<int>(type: "int", nullable: false),
                CurrentBalance = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                BankName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                AccountNumberMasked = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                RequiresReconciliation = table.Column<bool>(type: "bit", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FinanceAccounts", x => x.Id);
                table.ForeignKey(
                    name: "FK_FinanceAccounts_ChartOfAccounts_LedgerAccountId",
                    column: x => x.LedgerAccountId,
                    principalTable: "ChartOfAccounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_FinanceAccounts_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "JournalEntries",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                JournalNumber = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                AccountingDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                SourceDocumentType = table.Column<int>(type: "int", nullable: false),
                SourceDocumentId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                BranchId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                PostedOn = table.Column<DateTime>(type: "datetime2", nullable: true),
                PostedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                ReversalOfJournalEntryId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_JournalEntries", x => x.Id);
                table.ForeignKey(
                    name: "FK_JournalEntries_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_JournalEntries_JournalEntries_ReversalOfJournalEntryId",
                    column: x => x.ReversalOfJournalEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "Shelves",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                SpaceId = table.Column<int>(type: "int", nullable: false),
                ZoneId = table.Column<int>(type: "int", nullable: true),
                Code = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Level = table.Column<int>(type: "int", nullable: true),
                Row = table.Column<int>(type: "int", nullable: true),
                Column = table.Column<int>(type: "int", nullable: true),
                Capacity = table.Column<int>(type: "int", nullable: false),
                Used = table.Column<int>(type: "int", nullable: false),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Shelves", x => x.Id);
                table.ForeignKey(
                    name: "FK_Shelves_StorageSpaces_SpaceId",
                    column: x => x.SpaceId,
                    principalTable: "StorageSpaces",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_Shelves_StorageZones_ZoneId",
                    column: x => x.ZoneId,
                    principalTable: "StorageZones",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "OrderItems",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                Quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                UnitPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                DiscountedPrice = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                SaleUnit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                WeightUnit = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                SpaceId = table.Column<int>(type: "int", nullable: true),
                SpaceName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                ZoneId = table.Column<int>(type: "int", nullable: true),
                ZoneName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                ShelfId = table.Column<int>(type: "int", nullable: true),
                ShelfCode = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                SerialNumber = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                BatchCode = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                OrderId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderItems", x => x.Id);
                table.ForeignKey(
                    name: "FK_OrderItems_Orders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_OrderItems_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "OrderPromotions",
            columns: table => new
            {
                OrderId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                PromotionId = table.Column<int>(type: "int", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OrderPromotions", x => new { x.OrderId, x.PromotionId });
                table.ForeignKey(
                    name: "FK_OrderPromotions_Orders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_OrderPromotions_Promotions_PromotionId",
                    column: x => x.PromotionId,
                    principalTable: "Promotions",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ShippingAddressess",
            columns: table => new
            {
                OrderId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                AddressLine1 = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Street = table.Column<string>(type: "nvarchar(max)", nullable: false),
                City = table.Column<string>(type: "nvarchar(max)", nullable: false),
                State = table.Column<string>(type: "nvarchar(max)", nullable: false),
                PostalCode = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Country = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Latitude = table.Column<double>(type: "float", nullable: true),
                Longitude = table.Column<double>(type: "float", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ShippingAddressess", x => x.OrderId);
                table.ForeignKey(
                    name: "FK_ShippingAddressess_Orders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "InventoryBatch",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                BatchNumber = table.Column<string>(type: "nvarchar(max)", nullable: false),
                CostPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                SellingPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                Currency = table.Column<string>(type: "nvarchar(max)", nullable: false),
                PricingTier = table.Column<string>(type: "nvarchar(max)", nullable: false),
                EffectiveDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                ExpiryDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                SupplierId = table.Column<int>(type: "int", nullable: true),
                Quantity = table.Column<int>(type: "int", nullable: false),
                SoldQuantity = table.Column<int>(type: "int", nullable: false),
                Notes = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InventoryBatch", x => x.Id);
                table.ForeignKey(
                    name: "FK_InventoryBatch_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_InventoryBatch_Suppliers_SupplierId",
                    column: x => x.SupplierId,
                    principalTable: "Suppliers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "Payments",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                Method = table.Column<int>(type: "int", nullable: false),
                PaymentDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                TransactionId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                DueDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                FinanceAccountId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                SupplierId = table.Column<int>(type: "int", nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                OrderId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Payments", x => x.Id);
                table.ForeignKey(
                    name: "FK_Payments_Orders_OrderId",
                    column: x => x.OrderId,
                    principalTable: "Orders",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_Payments_Suppliers_SupplierId",
                    column: x => x.SupplierId,
                    principalTable: "Suppliers",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "ProductSuppliers",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                SupplierId = table.Column<int>(type: "int", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductSuppliers", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductSuppliers_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ProductSuppliers_Suppliers_SupplierId",
                    column: x => x.SupplierId,
                    principalTable: "Suppliers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ProductVariantOption",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                DisplayValue = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                ActualValue = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                DisplayOrder = table.Column<int>(type: "int", nullable: false),
                PriceAdjustment = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                StockQuantity = table.Column<int>(type: "int", nullable: true),
                Sku = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                IsAvailable = table.Column<bool>(type: "bit", nullable: true),
                DefinitionId = table.Column<int>(type: "int", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductVariantOption", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductVariantOption_ProductVariantDefinition_DefinitionId",
                    column: x => x.DefinitionId,
                    principalTable: "ProductVariantDefinition",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "RecurringFinancialObligations",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Category = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Currency = table.Column<int>(type: "int", nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                FinanceAccountId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Cycle = table.Column<int>(type: "int", nullable: false),
                NextDueDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                AutoPay = table.Column<bool>(type: "bit", nullable: false),
                VendorName = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: true),
                IsActive = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RecurringFinancialObligations", x => x.Id);
                table.ForeignKey(
                    name: "FK_RecurringFinancialObligations_FinanceAccounts_FinanceAccountId",
                    column: x => x.FinanceAccountId,
                    principalTable: "FinanceAccounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_RecurringFinancialObligations_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "FinancialTransactions",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                Code = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                Status = table.Column<int>(type: "int", nullable: false),
                SourceDocumentType = table.Column<int>(type: "int", nullable: false),
                SourceDocumentId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                Direction = table.Column<int>(type: "int", nullable: false),
                Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Currency = table.Column<int>(type: "int", nullable: false),
                PaymentMethod = table.Column<int>(type: "int", nullable: false),
                FinanceAccountId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                CostCenterId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                JournalEntryId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                Category = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                CounterpartyId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CounterpartyName = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: true),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                TransactionDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                ApprovedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                ApprovedOn = table.Column<DateTime>(type: "datetime2", nullable: true),
                IsAutomated = table.Column<bool>(type: "bit", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FinancialTransactions", x => x.Id);
                table.ForeignKey(
                    name: "FK_FinancialTransactions_CostCenters_CostCenterId",
                    column: x => x.CostCenterId,
                    principalTable: "CostCenters",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_FinancialTransactions_FinanceAccounts_FinanceAccountId",
                    column: x => x.FinanceAccountId,
                    principalTable: "FinanceAccounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_FinancialTransactions_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_FinancialTransactions_JournalEntries_JournalEntryId",
                    column: x => x.JournalEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "JournalEntryLines",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                JournalEntryId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                LedgerAccountId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                CostCenterId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                BranchId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                DebitAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                CreditAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Currency = table.Column<int>(type: "int", nullable: false),
                ExchangeRateToBase = table.Column<decimal>(type: "decimal(18,8)", nullable: false),
                Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_JournalEntryLines", x => x.Id);
                table.ForeignKey(
                    name: "FK_JournalEntryLines_ChartOfAccounts_LedgerAccountId",
                    column: x => x.LedgerAccountId,
                    principalTable: "ChartOfAccounts",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_JournalEntryLines_CostCenters_CostCenterId",
                    column: x => x.CostCenterId,
                    principalTable: "CostCenters",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_JournalEntryLines_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_JournalEntryLines_JournalEntries_JournalEntryId",
                    column: x => x.JournalEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PayrollRuns",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                TenantId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                PeriodCode = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                BranchId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                Status = table.Column<int>(type: "int", nullable: false),
                Currency = table.Column<int>(type: "int", nullable: false),
                ScheduledPaymentDate = table.Column<DateTime>(type: "datetime2", nullable: true),
                PaidOn = table.Column<DateTime>(type: "datetime2", nullable: true),
                JournalEntryId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PayrollRuns", x => x.Id);
                table.ForeignKey(
                    name: "FK_PayrollRuns_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PayrollRuns_JournalEntries_JournalEntryId",
                    column: x => x.JournalEntryId,
                    principalTable: "JournalEntries",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ProductStocks",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Quantity = table.Column<int>(type: "int", nullable: false),
                ReorderThreshold = table.Column<int>(type: "int", nullable: false),
                MinimumStockLevel = table.Column<int>(type: "int", nullable: false),
                WarehouseId = table.Column<int>(type: "int", nullable: true),
                SpaceId = table.Column<int>(type: "int", nullable: true),
                ZoneId = table.Column<int>(type: "int", nullable: true),
                ShelfId = table.Column<int>(type: "int", nullable: true),
                ProductInventoryBatchId = table.Column<long>(type: "bigint", nullable: true),
                ProductVariantOptionId = table.Column<int>(type: "int", nullable: true),
                ReservedQuantity = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                Sku = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                LocationNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                ProductId = table.Column<long>(type: "bigint", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProductStocks", x => x.Id);
                table.ForeignKey(
                    name: "FK_ProductStocks_InventoryBatch_ProductInventoryBatchId",
                    column: x => x.ProductInventoryBatchId,
                    principalTable: "InventoryBatch",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ProductStocks_ProductVariantOption_ProductVariantOptionId",
                    column: x => x.ProductVariantOptionId,
                    principalTable: "ProductVariantOption",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ProductStocks_Products_ProductId",
                    column: x => x.ProductId,
                    principalTable: "Products",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ProductStocks_Shelves_ShelfId",
                    column: x => x.ShelfId,
                    principalTable: "Shelves",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ProductStocks_StorageSpaces_SpaceId",
                    column: x => x.SpaceId,
                    principalTable: "StorageSpaces",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ProductStocks_StorageZones_ZoneId",
                    column: x => x.ZoneId,
                    principalTable: "StorageZones",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ProductStocks_Warehouse_WarehouseId",
                    column: x => x.WarehouseId,
                    principalTable: "Warehouse",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateTable(
            name: "PayrollLines",
            columns: table => new
            {
                Id = table.Column<string>(type: "nvarchar(450)", nullable: false),
                PayrollRunId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                EmployeeId = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                EmployeeName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                Position = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                BranchId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                BaseSalary = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Bonus = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                Deductions = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                TaxWithheld = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                InsuranceWithheld = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                NetPay = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PayrollLines", x => x.Id);
                table.ForeignKey(
                    name: "FK_PayrollLines_FinanceBranches_BranchId",
                    column: x => x.BranchId,
                    principalTable: "FinanceBranches",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_PayrollLines_PayrollRuns_PayrollRunId",
                    column: x => x.PayrollRunId,
                    principalTable: "PayrollRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "InventoryTransaction",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Type = table.Column<int>(type: "int", nullable: false),
                Quantity = table.Column<int>(type: "int", nullable: false),
                TransactionDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                ReferenceId = table.Column<string>(type: "nvarchar(max)", nullable: false),
                Notes = table.Column<string>(type: "nvarchar(max)", nullable: false),
                InventoryItemId = table.Column<int>(type: "int", nullable: false),
                ProductStockId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InventoryTransaction", x => x.Id);
                table.ForeignKey(
                    name: "FK_InventoryTransaction_ProductStocks_ProductStockId",
                    column: x => x.ProductStockId,
                    principalTable: "ProductStocks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "StockReservation",
            columns: table => new
            {
                Id = table.Column<int>(type: "int", nullable: false)
                    .Annotation("SqlServer:Identity", "1, 1"),
                Quantity = table.Column<int>(type: "int", nullable: false),
                ExpiryDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                InventoryItemId = table.Column<int>(type: "int", nullable: false),
                ProductStockId = table.Column<long>(type: "bigint", nullable: false),
                CreatedBy = table.Column<string>(type: "nvarchar(max)", nullable: true),
                CreatedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                ModifiedBy = table.Column<string>(type: "nvarchar(max)", nullable: false),
                ModifiedTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                IsDeleted = table.Column<bool>(type: "bit", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StockReservation", x => x.Id);
                table.ForeignKey(
                    name: "FK_StockReservation_ProductStocks_ProductStockId",
                    column: x => x.ProductStockId,
                    principalTable: "ProductStocks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AccountingPeriods_TenantId_StartsOn_EndsOn",
            table: "AccountingPeriods",
            columns: new[] { "TenantId", "StartsOn", "EndsOn" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AttributeDefinitions_Code_DataType",
            table: "AttributeDefinitions",
            columns: new[] { "Code", "DataType" },
            unique: true,
            filter: "[IsDeleted] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_AttributeOptions_AttributeDefinitionId",
            table: "AttributeOptions",
            column: "AttributeDefinitionId");

        migrationBuilder.CreateIndex(
            name: "IX_BannerPlacementMap_PlacementId",
            table: "BannerPlacementMap",
            column: "PlacementId");

        migrationBuilder.CreateIndex(
            name: "IX_Banners_IsActive_Priority",
            table: "Banners",
            columns: new[] { "IsActive", "Priority" });

        migrationBuilder.CreateIndex(
            name: "IX_BehaviorGoals_UserId_CreatedAt",
            table: "BehaviorGoals",
            columns: new[] { "UserId", "CreatedAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_BrandCategories_BrandId_CategoryId",
            table: "BrandCategories",
            columns: new[] { "BrandId", "CategoryId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_BrandCategories_CategoryId",
            table: "BrandCategories",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_Brands_Name",
            table: "Brands",
            column: "Name",
            unique: true,
            filter: "[IsDeleted] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Categories_Name",
            table: "Categories",
            column: "Name",
            unique: true,
            filter: "[IsDeleted] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_Categories_ParentCategoryId",
            table: "Categories",
            column: "ParentCategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_CategoryAttributeDefinitions_AttributeDefinitionId",
            table: "CategoryAttributeDefinitions",
            column: "AttributeDefinitionId");

        migrationBuilder.CreateIndex(
            name: "IX_CategoryAttributeDefinitions_CategoryId_AttributeDefinitionId",
            table: "CategoryAttributeDefinitions",
            columns: new[] { "CategoryId", "AttributeDefinitionId" },
            unique: true,
            filter: "[IsDeleted] = 0");

        migrationBuilder.CreateIndex(
            name: "IX_CategoryAttributes_CategoryId",
            table: "CategoryAttributes",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_CategoryPromotions_PromotionId",
            table: "CategoryPromotions",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_ChartOfAccounts_ParentAccountId",
            table: "ChartOfAccounts",
            column: "ParentAccountId");

        migrationBuilder.CreateIndex(
            name: "IX_ChartOfAccounts_TenantId_Code",
            table: "ChartOfAccounts",
            columns: new[] { "TenantId", "Code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_CostCenters_BranchId",
            table: "CostCenters",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_CostCenters_ParentCostCenterId",
            table: "CostCenters",
            column: "ParentCostCenterId");

        migrationBuilder.CreateIndex(
            name: "IX_CostCenters_TenantId_Code",
            table: "CostCenters",
            columns: new[] { "TenantId", "Code" },
            unique: true);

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
            name: "IX_Discounts_PromotionId",
            table: "Discounts",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_FinanceAccounts_BranchId",
            table: "FinanceAccounts",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_FinanceAccounts_LedgerAccountId",
            table: "FinanceAccounts",
            column: "LedgerAccountId");

        migrationBuilder.CreateIndex(
            name: "IX_FinanceBranches_TenantId_Code",
            table: "FinanceBranches",
            columns: new[] { "TenantId", "Code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FinanceTenants_Code",
            table: "FinanceTenants",
            column: "Code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FinancialApprovalLogs_TenantId_EntityName_EntityId",
            table: "FinancialApprovalLogs",
            columns: new[] { "TenantId", "EntityName", "EntityId" });

        migrationBuilder.CreateIndex(
            name: "IX_FinancialAuditLogs_TenantId_EntityName_EntityId_CreatedTime",
            table: "FinancialAuditLogs",
            columns: new[] { "TenantId", "EntityName", "EntityId", "CreatedTime" });

        migrationBuilder.CreateIndex(
            name: "IX_FinancialTransactions_BranchId",
            table: "FinancialTransactions",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_FinancialTransactions_CostCenterId",
            table: "FinancialTransactions",
            column: "CostCenterId");

        migrationBuilder.CreateIndex(
            name: "IX_FinancialTransactions_FinanceAccountId",
            table: "FinancialTransactions",
            column: "FinanceAccountId");

        migrationBuilder.CreateIndex(
            name: "IX_FinancialTransactions_JournalEntryId",
            table: "FinancialTransactions",
            column: "JournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_FinancialTransactions_TenantId_Code",
            table: "FinancialTransactions",
            columns: new[] { "TenantId", "Code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_InventoryBatch_ProductId",
            table: "InventoryBatch",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_InventoryBatch_SupplierId",
            table: "InventoryBatch",
            column: "SupplierId");

        migrationBuilder.CreateIndex(
            name: "IX_InventoryTransaction_ProductStockId",
            table: "InventoryTransaction",
            column: "ProductStockId");

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntries_BranchId",
            table: "JournalEntries",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntries_ReversalOfJournalEntryId",
            table: "JournalEntries",
            column: "ReversalOfJournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntries_TenantId_JournalNumber",
            table: "JournalEntries",
            columns: new[] { "TenantId", "JournalNumber" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntryLines_BranchId",
            table: "JournalEntryLines",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntryLines_CostCenterId",
            table: "JournalEntryLines",
            column: "CostCenterId");

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntryLines_JournalEntryId",
            table: "JournalEntryLines",
            column: "JournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_JournalEntryLines_LedgerAccountId",
            table: "JournalEntryLines",
            column: "LedgerAccountId");

        migrationBuilder.CreateIndex(
            name: "IX_OrderItems_OrderId",
            table: "OrderItems",
            column: "OrderId");

        migrationBuilder.CreateIndex(
            name: "IX_OrderItems_ProductId",
            table: "OrderItems",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_OrderPromotions_PromotionId",
            table: "OrderPromotions",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_BasketId",
            table: "Orders",
            column: "BasketId");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerId",
            table: "Orders",
            column: "CustomerId");

        migrationBuilder.CreateIndex(
            name: "IX_Orders_CustomerId_CreatedTime",
            table: "Orders",
            columns: new[] { "CustomerId", "CreatedTime" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "IX_Orders_UserId",
            table: "Orders",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_Payments_OrderId",
            table: "Payments",
            column: "OrderId");

        migrationBuilder.CreateIndex(
            name: "IX_Payments_SupplierId",
            table: "Payments",
            column: "SupplierId");

        migrationBuilder.CreateIndex(
            name: "IX_PayrollLines_BranchId",
            table: "PayrollLines",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_PayrollLines_PayrollRunId",
            table: "PayrollLines",
            column: "PayrollRunId");

        migrationBuilder.CreateIndex(
            name: "IX_PayrollRuns_BranchId",
            table: "PayrollRuns",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_PayrollRuns_JournalEntryId",
            table: "PayrollRuns",
            column: "JournalEntryId");

        migrationBuilder.CreateIndex(
            name: "IX_PayrollRuns_TenantId_PeriodCode_BranchId",
            table: "PayrollRuns",
            columns: new[] { "TenantId", "PeriodCode", "BranchId" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributes_ProductId",
            table: "ProductAttributes",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributeValues_AttributeDefinitionId",
            table: "ProductAttributeValues",
            column: "AttributeDefinitionId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributeValues_AttributeOptionId",
            table: "ProductAttributeValues",
            column: "AttributeOptionId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributeValues_ProductId",
            table: "ProductAttributeValues",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductAttributeValues_ProductId_AttributeDefinitionId",
            table: "ProductAttributeValues",
            columns: new[] { "ProductId", "AttributeDefinitionId" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductContentBlocks_ProductId_SortOrder",
            table: "ProductContentBlocks",
            columns: new[] { "ProductId", "SortOrder" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductDimensions_ProductId",
            table: "ProductDimensions",
            column: "ProductId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ProductImages_ProductId",
            table: "ProductImages",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductImages_ProductId_IsPrimary",
            table: "ProductImages",
            columns: new[] { "ProductId", "IsPrimary" });

        migrationBuilder.CreateIndex(
            name: "IX_ProductPromotions_PromotionId",
            table: "ProductPromotions",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductReviews_ProductId",
            table: "ProductReviews",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductReviews_UserId",
            table: "ProductReviews",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_Products_BrandId",
            table: "Products",
            column: "BrandId");

        migrationBuilder.CreateIndex(
            name: "IX_Products_CategoryId",
            table: "Products",
            column: "CategoryId");

        migrationBuilder.CreateIndex(
            name: "IX_Products_CategoryId_Status_CreatedTime",
            table: "Products",
            columns: new[] { "CategoryId", "Status", "CreatedTime" },
            descending: new[] { false, false, true });

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_ProductId",
            table: "ProductStocks",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_ProductInventoryBatchId",
            table: "ProductStocks",
            column: "ProductInventoryBatchId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_ProductVariantOptionId",
            table: "ProductStocks",
            column: "ProductVariantOptionId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_ShelfId",
            table: "ProductStocks",
            column: "ShelfId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_SpaceId",
            table: "ProductStocks",
            column: "SpaceId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_WarehouseId",
            table: "ProductStocks",
            column: "WarehouseId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductStocks_ZoneId",
            table: "ProductStocks",
            column: "ZoneId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductSuppliers_ProductId",
            table: "ProductSuppliers",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductSuppliers_SupplierId",
            table: "ProductSuppliers",
            column: "SupplierId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductTags_ProductId",
            table: "ProductTags",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductTags_TagId",
            table: "ProductTags",
            column: "TagId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductUnitPrices_ProductId",
            table: "ProductUnitPrices",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductVariantDefinition_ProductId",
            table: "ProductVariantDefinition",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductVariantOption_DefinitionId",
            table: "ProductVariantOption",
            column: "DefinitionId");

        migrationBuilder.CreateIndex(
            name: "IX_ProductVariantOption_Sku",
            table: "ProductVariantOption",
            column: "Sku",
            unique: true,
            filter: "[Sku] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ProductVariants_ProductId",
            table: "ProductVariants",
            column: "ProductId");

        migrationBuilder.CreateIndex(
            name: "IX_PromotionConditions_PromotionId",
            table: "PromotionConditions",
            column: "PromotionId");

        migrationBuilder.CreateIndex(
            name: "IX_Promotions_PromotionCode",
            table: "Promotions",
            column: "PromotionCode");

        migrationBuilder.CreateIndex(
            name: "IX_RecurringFinancialObligations_BranchId",
            table: "RecurringFinancialObligations",
            column: "BranchId");

        migrationBuilder.CreateIndex(
            name: "IX_RecurringFinancialObligations_FinanceAccountId",
            table: "RecurringFinancialObligations",
            column: "FinanceAccountId");

        migrationBuilder.CreateIndex(
            name: "IX_RolePermissions_PermissionKey",
            table: "RolePermissions",
            column: "PermissionKey");

        migrationBuilder.CreateIndex(
            name: "IX_Shelves_Code",
            table: "Shelves",
            column: "Code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Shelves_SpaceId",
            table: "Shelves",
            column: "SpaceId");

        migrationBuilder.CreateIndex(
            name: "IX_Shelves_ZoneId",
            table: "Shelves",
            column: "ZoneId");

        migrationBuilder.CreateIndex(
            name: "IX_StockReservation_ProductStockId",
            table: "StockReservation",
            column: "ProductStockId");

        migrationBuilder.CreateIndex(
            name: "IX_StorageSpaces_Code",
            table: "StorageSpaces",
            column: "Code",
            unique: true,
            filter: "[Code] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_StorageZones_SpaceId",
            table: "StorageZones",
            column: "SpaceId");

        migrationBuilder.CreateIndex(
            name: "IX_Suppliers_UserId",
            table: "Suppliers",
            column: "UserId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_Tags_Name",
            table: "Tags",
            column: "Name",
            unique: true,
            filter: "[IsDeleted] = 0");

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
            name: "IX_UserAddresses_UserId",
            table: "UserAddresses",
            column: "UserId");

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
            name: "IX_UserPermissions_PermissionKey",
            table: "UserPermissions",
            column: "PermissionKey");

        migrationBuilder.CreateIndex(
            name: "IX_UserRoles_RoleId",
            table: "UserRoles",
            column: "RoleId");

        migrationBuilder.CreateIndex(
            name: "IX_Users_Email",
            table: "Users",
            column: "Email",
            unique: true,
            filter: "[Email] IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_Users_Username",
            table: "Users",
            column: "Username",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AccountingPeriods");

        migrationBuilder.DropTable(
            name: "BannerPlacementMap");

        migrationBuilder.DropTable(
            name: "BehaviorGoals");

        migrationBuilder.DropTable(
            name: "BrandCategories");

        migrationBuilder.DropTable(
            name: "CategoryAttributeDefinitions");

        migrationBuilder.DropTable(
            name: "CategoryAttributes");

        migrationBuilder.DropTable(
            name: "CategoryPromotions");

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
            name: "Discounts");

        migrationBuilder.DropTable(
            name: "FinancialApprovalLogs");

        migrationBuilder.DropTable(
            name: "FinancialAuditLogs");

        migrationBuilder.DropTable(
            name: "FinancialTransactions");

        migrationBuilder.DropTable(
            name: "InventoryTransaction");

        migrationBuilder.DropTable(
            name: "JournalEntryLines");

        migrationBuilder.DropTable(
            name: "OrderItems");

        migrationBuilder.DropTable(
            name: "OrderPromotions");

        migrationBuilder.DropTable(
            name: "Payments");

        migrationBuilder.DropTable(
            name: "PayrollLines");

        migrationBuilder.DropTable(
            name: "ProductAttributes");

        migrationBuilder.DropTable(
            name: "ProductAttributeValues");

        migrationBuilder.DropTable(
            name: "ProductContentBlocks");

        migrationBuilder.DropTable(
            name: "ProductDimensions");

        migrationBuilder.DropTable(
            name: "ProductImages");

        migrationBuilder.DropTable(
            name: "ProductPromotions");

        migrationBuilder.DropTable(
            name: "ProductReviews");

        migrationBuilder.DropTable(
            name: "ProductSuppliers");

        migrationBuilder.DropTable(
            name: "ProductTags");

        migrationBuilder.DropTable(
            name: "ProductUnitPrices");

        migrationBuilder.DropTable(
            name: "ProductVariants");

        migrationBuilder.DropTable(
            name: "PromotionConditions");

        migrationBuilder.DropTable(
            name: "RecurringFinancialObligations");

        migrationBuilder.DropTable(
            name: "RolePermissions");

        migrationBuilder.DropTable(
            name: "ShippingAddressess");

        migrationBuilder.DropTable(
            name: "StockReservation");

        migrationBuilder.DropTable(
            name: "UserActivities");

        migrationBuilder.DropTable(
            name: "UserAddresses");

        migrationBuilder.DropTable(
            name: "UserAnonymousLinks");

        migrationBuilder.DropTable(
            name: "UserPermissions");

        migrationBuilder.DropTable(
            name: "UserProfiles");

        migrationBuilder.DropTable(
            name: "UserRoles");

        migrationBuilder.DropTable(
            name: "BannerPlacement");

        migrationBuilder.DropTable(
            name: "Banners");

        migrationBuilder.DropTable(
            name: "CostCenters");

        migrationBuilder.DropTable(
            name: "PayrollRuns");

        migrationBuilder.DropTable(
            name: "AttributeOptions");

        migrationBuilder.DropTable(
            name: "Tags");

        migrationBuilder.DropTable(
            name: "Promotions");

        migrationBuilder.DropTable(
            name: "FinanceAccounts");

        migrationBuilder.DropTable(
            name: "Orders");

        migrationBuilder.DropTable(
            name: "ProductStocks");

        migrationBuilder.DropTable(
            name: "Roles");

        migrationBuilder.DropTable(
            name: "JournalEntries");

        migrationBuilder.DropTable(
            name: "AttributeDefinitions");

        migrationBuilder.DropTable(
            name: "ChartOfAccounts");

        migrationBuilder.DropTable(
            name: "InventoryBatch");

        migrationBuilder.DropTable(
            name: "ProductVariantOption");

        migrationBuilder.DropTable(
            name: "Shelves");

        migrationBuilder.DropTable(
            name: "Warehouse");

        migrationBuilder.DropTable(
            name: "FinanceBranches");

        migrationBuilder.DropTable(
            name: "Suppliers");

        migrationBuilder.DropTable(
            name: "ProductVariantDefinition");

        migrationBuilder.DropTable(
            name: "StorageZones");

        migrationBuilder.DropTable(
            name: "FinanceTenants");

        migrationBuilder.DropTable(
            name: "Users");

        migrationBuilder.DropTable(
            name: "Products");

        migrationBuilder.DropTable(
            name: "StorageSpaces");

        migrationBuilder.DropTable(
            name: "Brands");

        migrationBuilder.DropTable(
            name: "Categories");
    }
}
