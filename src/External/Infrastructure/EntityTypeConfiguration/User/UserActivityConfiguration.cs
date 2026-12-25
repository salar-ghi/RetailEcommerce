namespace Infrastructure.EntityTypeConfiguration;

public class UserActivityConfiguration : IEntityTypeConfiguration<UserActivity>
{
    public void Configure(EntityTypeBuilder<UserActivity> builder)
    {
        builder.ToTable("UserActivities");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.EventId)
            .IsRequired()
            .HasMaxLength(40);

        builder.Property(x => x.EventType)
            .IsRequired()
            .HasMaxLength(64);

        builder.Property(x => x.Platform)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(x => x.Action)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.UserId)
            .HasMaxLength(150);

        builder.Property(x => x.AnonymousId)
            .HasMaxLength(100);

        builder.Property(x => x.SessionId)
            .HasMaxLength(150);

        builder.Property(x => x.EntityType)
            .HasMaxLength(100);

        builder.Property(x => x.EntityId)
            .HasMaxLength(100);

        builder.Property(x => x.DeviceType)
            .HasMaxLength(20);

        builder.Property(x => x.Value)
            .HasPrecision(18, 2);

        builder.Property(x => x.Path)
            .HasMaxLength(500);

        builder.Property(x => x.Method)
            .HasMaxLength(20);

        builder.Property(x => x.UtmSource)
            .HasMaxLength(100);

        builder.Property(x => x.UtmMedium)
            .HasMaxLength(100);

        builder.Property(x => x.UtmCampaign)
            .HasMaxLength(150);

        builder.Property(x => x.UtmContent)
            .HasMaxLength(150);

        builder.Property(x => x.UtmTerm)
            .HasMaxLength(150);

        builder.Property(x => x.Viewport)
            .HasMaxLength(32);

        builder.Property(x => x.Referrer)
            .HasMaxLength(500);

        builder.Property(x => x.IpAddress)
            .HasMaxLength(100);

        builder.Property(x => x.IpMasked)
            .HasMaxLength(64);

        builder.Property(x => x.IpHash)
            .HasMaxLength(64);

        builder.Property(x => x.UserAgent)
            .HasMaxLength(500);

        builder.Property(x => x.UserAgentFamily)
            .HasMaxLength(64);

        builder.Property(x => x.MetadataJson)
            .HasColumnType("nvarchar(max)");

        builder.Property(x => x.OccurredAtUtc)
            .IsRequired();

        builder.Property(x => x.ReceivedAtUtc)
            .IsRequired();

        builder.Property(x => x.CreatedTime)
            .IsRequired();

        // Idempotency key: unique index (created with IGNORE_DUP_KEY = ON in SQL Server migration)
        builder.HasIndex(x => x.EventId)
            .IsUnique()
            .HasDatabaseName("UX_UserActivities_EventId");

        // Targeted composite indexes for funnel, entity, profile, session, and stitched identity queries.
        // MetadataJson is intentionally left unindexed to maximize write throughput.
        builder.HasIndex(x => new { x.EventType, x.OccurredAtUtc })
            .HasDatabaseName("IX_UserActivities_EventType_OccurredAtUtc");

        builder.HasIndex(x => new { x.EntityType, x.EntityId, x.OccurredAtUtc })
            .HasDatabaseName("IX_UserActivities_EntityType_EntityId_OccurredAtUtc");

        builder.HasIndex(x => new { x.UserId, x.OccurredAtUtc })
            .HasDatabaseName("IX_UserActivities_UserId_OccurredAtUtc");

        builder.HasIndex(x => new { x.SessionId, x.OccurredAtUtc })
            .HasDatabaseName("IX_UserActivities_SessionId_OccurredAtUtc");

        builder.HasIndex(x => new { x.AnonymousId, x.OccurredAtUtc })
            .HasDatabaseName("IX_UserActivities_AnonymousId_OccurredAtUtc");

        builder.HasIndex(x => x.OccurredAtUtc)
            .HasDatabaseName("IX_UserActivities_OccurredAtUtc");
    }
}
