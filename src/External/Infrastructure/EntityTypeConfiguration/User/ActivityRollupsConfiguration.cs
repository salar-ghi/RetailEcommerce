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

        builder.Property(x => x.Placement)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.DeviceType)
            .IsRequired()
            .HasMaxLength(20);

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
