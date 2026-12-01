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

public class DailySearchTermConfiguration : IEntityTypeConfiguration<DailySearchTerm>
{
    public void Configure(EntityTypeBuilder<DailySearchTerm> builder)
    {
        builder.ToTable("DailySearchTerms");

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
            .HasDatabaseName("UX_DailySearchTerms_Date_Term");
    }
}
