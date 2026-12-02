namespace Infrastructure.EntityTypeConfiguration;

public class UserAnonymousLinkConfiguration : IEntityTypeConfiguration<UserAnonymousLink>
{
    public void Configure(EntityTypeBuilder<UserAnonymousLink> builder)
    {
        builder.ToTable("UserAnonymousLinks");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.AnonymousId)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.UserId)
            .IsRequired()
            .HasMaxLength(150);

        builder.Property(x => x.FirstSeenAtUtc)
            .IsRequired();

        builder.Property(x => x.LastSeenAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.AnonymousId, x.UserId })
            .IsUnique()
            .HasDatabaseName("UX_UserAnonymousLinks_AnonymousId_UserId");

        builder.HasIndex(x => x.UserId)
            .HasDatabaseName("IX_UserAnonymousLinks_UserId");
    }
}

public class DailyFunnelMetricConfiguration : IEntityTypeConfiguration<DailyFunnelMetric>
{
    public void Configure(EntityTypeBuilder<DailyFunnelMetric> builder)
    {
        builder.ToTable("DailyFunnelMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.DeviceType)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.UtmSource)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.PurchaseRevenue)
            .HasPrecision(18, 2);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.DeviceType, x.UtmSource })
            .IsUnique()
            .HasDatabaseName("UX_DailyFunnelMetrics_Date_Device_Source");
    }
}

public class DailyProductMetricConfiguration : IEntityTypeConfiguration<DailyProductMetric>
{
    public void Configure(EntityTypeBuilder<DailyProductMetric> builder)
    {
        builder.ToTable("DailyProductMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.ProductId)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.ProductName)
            .HasMaxLength(300);

        builder.Property(x => x.CategoryName)
            .HasMaxLength(200);

        builder.Property(x => x.CoverImage)
            .HasMaxLength(500);

        builder.Property(x => x.PricingStrategy)
            .HasMaxLength(30);

        builder.Property(x => x.UnitPrice)
            .HasPrecision(18, 2);

        builder.Property(x => x.PurchaseRevenue)
            .HasPrecision(18, 2);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.ProductId })
            .IsUnique()
            .HasDatabaseName("UX_DailyProductMetrics_Date_ProductId");

        builder.HasIndex(x => x.ProductId)
            .HasDatabaseName("IX_DailyProductMetrics_ProductId");
    }
}

public class DailySearchMetricConfiguration : IEntityTypeConfiguration<DailySearchMetric>
{
    public void Configure(EntityTypeBuilder<DailySearchMetric> builder)
    {
        builder.ToTable("DailySearchMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.SearchTerm)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.SearchTerm })
            .IsUnique()
            .HasDatabaseName("UX_DailySearchMetrics_Date_Term");
    }
}

public class DailyBannerMetricConfiguration : IEntityTypeConfiguration<DailyBannerMetric>
{
    public void Configure(EntityTypeBuilder<DailyBannerMetric> builder)
    {
        builder.ToTable("DailyBannerMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.BannerId)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.BannerName)
            .HasMaxLength(300);

        builder.Property(x => x.Placement)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.DeviceType)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.AttributedRevenue)
            .HasPrecision(18, 2);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.BannerId, x.Placement, x.DeviceType })
            .IsUnique()
            .HasDatabaseName("UX_DailyBannerMetrics_Date_Banner_Placement_Device");
    }
}

public class DailyWebVitalConfiguration : IEntityTypeConfiguration<DailyWebVital>
{
    public void Configure(EntityTypeBuilder<DailyWebVital> builder)
    {
        builder.ToTable("DailyWebVitals");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.MetricName)
            .IsRequired()
            .HasMaxLength(32);

        builder.Property(x => x.RouteGroup)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(x => x.DeviceType)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.MetricName, x.RouteGroup, x.DeviceType })
            .IsUnique()
            .HasDatabaseName("UX_DailyWebVitals_Date_Metric_Route_Device");
    }
}

public class DailyCampaignMetricConfiguration : IEntityTypeConfiguration<DailyCampaignMetric>
{
    public void Configure(EntityTypeBuilder<DailyCampaignMetric> builder)
    {
        builder.ToTable("DailyCampaignMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.UtmSource)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.UtmMedium)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.UtmCampaign)
            .IsRequired()
            .HasMaxLength(150);

        builder.Property(x => x.DeviceType)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.PurchaseRevenue)
            .HasPrecision(18, 2);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.UtmSource, x.UtmMedium, x.UtmCampaign, x.DeviceType })
            .IsUnique()
            .HasDatabaseName("UX_DailyCampaignMetrics_Date_Utm_Device");
    }
}

public class DailyUserMetricConfiguration : IEntityTypeConfiguration<DailyUserMetric>
{
    public void Configure(EntityTypeBuilder<DailyUserMetric> builder)
    {
        builder.ToTable("DailyUserMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.VisitorKey)
            .IsRequired()
            .HasMaxLength(160);

        builder.Property(x => x.UserId)
            .HasMaxLength(150);

        builder.Property(x => x.AnonymousId)
            .HasMaxLength(100);

        builder.Property(x => x.TotalRevenue)
            .HasPrecision(18, 2);

        builder.Property(x => x.PrimaryDevice)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.LastUtmSource)
            .HasMaxLength(100);

        builder.Property(x => x.LastUtmCampaign)
            .HasMaxLength(150);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.VisitorKey })
            .IsUnique()
            .HasDatabaseName("UX_DailyUserMetrics_Date_VisitorKey");

        builder.HasIndex(x => new { x.UserId, x.MetricDateUtc })
            .HasDatabaseName("IX_DailyUserMetrics_UserId_Date");

        builder.HasIndex(x => new { x.MetricDateUtc, x.IsAnonymous, x.LastActiveAtUtc })
            .HasDatabaseName("IX_DailyUserMetrics_Date_Anon_LastActive");
    }
}

public class DailyCheckoutStepMetricConfiguration : IEntityTypeConfiguration<DailyCheckoutStepMetric>
{
    public void Configure(EntityTypeBuilder<DailyCheckoutStepMetric> builder)
    {
        builder.ToTable("DailyCheckoutStepMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.StepName)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.DeviceType)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.TotalValue)
            .HasPrecision(18, 2);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.Step, x.DeviceType })
            .IsUnique()
            .HasDatabaseName("UX_DailyCheckoutStepMetrics_Date_Step_Device");
    }
}

public class DailyCheckoutFrictionMetricConfiguration : IEntityTypeConfiguration<DailyCheckoutFrictionMetric>
{
    public void Configure(EntityTypeBuilder<DailyCheckoutFrictionMetric> builder)
    {
        builder.ToTable("DailyCheckoutFrictionMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.StepLabel)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.InvalidField)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.DeviceType)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.TopReason)
            .HasMaxLength(200);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.Step, x.InvalidField, x.DeviceType })
            .IsUnique()
            .HasDatabaseName("UX_DailyCheckoutFrictionMetrics_Date_Step_Field_Device");
    }
}

public class DailyFilterGapMetricConfiguration : IEntityTypeConfiguration<DailyFilterGapMetric>
{
    public void Configure(EntityTypeBuilder<DailyFilterGapMetric> builder)
    {
        builder.ToTable("DailyFilterGapMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.CategorySlug)
            .IsRequired()
            .HasMaxLength(150);

        builder.Property(x => x.Brands)
            .IsRequired()
            .HasMaxLength(300);

        builder.Property(x => x.AttrKeys)
            .IsRequired()
            .HasMaxLength(300);

        builder.Property(x => x.FilterSignature)
            .IsRequired()
            .HasMaxLength(500);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.CategorySlug, x.Brands, x.AttrKeys })
            .IsUnique()
            .HasDatabaseName("UX_DailyFilterGapMetrics_Date_Category_Brands_Attrs");
    }
}

public class DailyPricingStrategyMetricConfiguration : IEntityTypeConfiguration<DailyPricingStrategyMetric>
{
    public void Configure(EntityTypeBuilder<DailyPricingStrategyMetric> builder)
    {
        builder.ToTable("DailyPricingStrategyMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.PricingStrategy)
            .IsRequired()
            .HasMaxLength(30);

        builder.Property(x => x.PurchaseRevenue)
            .HasPrecision(18, 2);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.PricingStrategy })
            .IsUnique()
            .HasDatabaseName("UX_DailyPricingStrategyMetrics_Date_Strategy");
    }
}

public class DailyPromoMetricConfiguration : IEntityTypeConfiguration<DailyPromoMetric>
{
    public void Configure(EntityTypeBuilder<DailyPromoMetric> builder)
    {
        builder.ToTable("DailyPromoMetrics");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.MetricDateUtc)
            .HasColumnType("date")
            .IsRequired();

        builder.Property(x => x.Code)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.TopFailReason)
            .HasMaxLength(200);

        builder.Property(x => x.AttributedRevenue)
            .HasPrecision(18, 2);

        builder.Property(x => x.UpdatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.MetricDateUtc, x.Code })
            .IsUnique()
            .HasDatabaseName("UX_DailyPromoMetrics_Date_Code");
    }
}

public class BehaviorGoalConfiguration : IEntityTypeConfiguration<BehaviorGoal>
{
    public void Configure(EntityTypeBuilder<BehaviorGoal> builder)
    {
        builder.ToTable("BehaviorGoals");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasMaxLength(64);

        builder.Property(x => x.Title)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(x => x.MetricKey)
            .IsRequired()
            .HasMaxLength(80);

        builder.Property(x => x.TargetValue)
            .HasPrecision(18, 2);

        builder.Property(x => x.Unit)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.Direction)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.Range)
            .IsRequired()
            .HasMaxLength(10);

        builder.Property(x => x.TeamOwner)
            .IsRequired()
            .HasMaxLength(20);

        builder.Property(x => x.UserId)
            .HasMaxLength(150);

        builder.Property(x => x.Notes)
            .HasMaxLength(500);

        builder.Property(x => x.CreatedByUserId)
            .HasMaxLength(150);

        builder.Property(x => x.CreatedAtUtc)
            .IsRequired();

        builder.HasIndex(x => new { x.UserId, x.CreatedAtUtc })
            .HasDatabaseName("IX_BehaviorGoals_UserId_CreatedAt");
    }
}
