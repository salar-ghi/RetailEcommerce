using Domain.Entities;
using Infrastructure.EntityTypeConfiguration;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Data;

/// <summary>
/// Dedicated lightweight DbContext pooled separately from AppDbContext so
/// high-throughput background activity writes and nightly rollups never
/// contend with request-scoped Order/Basket transactions or AuditInterceptor.
/// </summary>
public class ActivityDbContext : DbContext
{
    public DbSet<UserActivity> UserActivities { get; set; } = null!;
    public DbSet<UserAnonymousLink> UserAnonymousLinks { get; set; } = null!;
    public DbSet<DailyProductMetric> DailyProductMetrics { get; set; } = null!;
    public DbSet<DailyCampaignMetric> DailyCampaignMetrics { get; set; } = null!;
    public DbSet<DailySearchTerm> DailySearchTerms { get; set; } = null!;

    public ActivityDbContext(DbContextOptions<ActivityDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new UserActivityConfiguration());
        modelBuilder.ApplyConfiguration(new UserAnonymousLinkConfiguration());
        modelBuilder.ApplyConfiguration(new DailyProductMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyCampaignMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailySearchTermConfiguration());
    }
}
