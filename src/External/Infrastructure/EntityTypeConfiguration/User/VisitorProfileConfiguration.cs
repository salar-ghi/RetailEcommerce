using Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Infrastructure.EntityTypeConfiguration;

public class VisitorProfileConfiguration : IEntityTypeConfiguration<VisitorProfile>
{
    public void Configure(EntityTypeBuilder<VisitorProfile> builder)
    {
        builder.ToTable("VisitorProfiles");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.AnonymousId)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(x => x.LinkedUserId)
            .HasMaxLength(150);

        builder.Property(x => x.FirstSeenAtUtc)
            .IsRequired();

        builder.Property(x => x.LastSeenAtUtc)
            .IsRequired();

        builder.Property(x => x.LastIpAddress)
            .HasMaxLength(45);

        builder.Property(x => x.LastIpMasked)
            .HasMaxLength(64);

        builder.Property(x => x.LastDeviceType)
            .HasMaxLength(20);

        builder.Property(x => x.LastUserAgentFamily)
            .HasMaxLength(64);

        builder.Property(x => x.LastViewport)
            .HasMaxLength(32);

        builder.Property(x => x.LastLanguage)
            .HasMaxLength(32);

        builder.Property(x => x.LastTimezone)
            .HasMaxLength(64);

        builder.Property(x => x.FirstReferrer)
            .HasMaxLength(500);

        builder.Property(x => x.FirstLandingPath)
            .HasMaxLength(500);

        builder.Property(x => x.LastPath)
            .HasMaxLength(500);

        builder.Property(x => x.FirstUtmSource)
            .HasMaxLength(100);

        builder.Property(x => x.FirstUtmMedium)
            .HasMaxLength(100);

        builder.Property(x => x.FirstUtmCampaign)
            .HasMaxLength(150);

        builder.Property(x => x.LastUtmSource)
            .HasMaxLength(100);

        builder.Property(x => x.LastUtmCampaign)
            .HasMaxLength(150);

        builder.HasIndex(x => x.AnonymousId)
            .IsUnique()
            .HasDatabaseName("UX_VisitorProfiles_AnonymousId");

        builder.HasIndex(x => x.LinkedUserId)
            .HasDatabaseName("IX_VisitorProfiles_LinkedUserId");

        builder.HasIndex(x => x.LastSeenAtUtc)
            .HasDatabaseName("IX_VisitorProfiles_LastSeenAtUtc");
    }
}
