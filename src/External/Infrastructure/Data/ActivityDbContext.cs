using Domain.Entities;
using Infrastructure.EntityTypeConfiguration;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Data;

/// <summary>
/// Dedicated lightweight DbContext pooled separately from AppDbContext so
/// high-throughput background activity writes, periodic rollups, and analytics reads
/// never contend with request-scoped Order/Basket transactions or AuditInterceptor.
/// </summary>
public class ActivityDbContext : DbContext
{
    public DbSet<UserActivity> UserActivities { get; set; } = null!;
    public DbSet<UserAnonymousLink> UserAnonymousLinks { get; set; } = null!;
    public DbSet<VisitorProfile> VisitorProfiles { get; set; } = null!;
    public DbSet<DailyFunnelMetric> DailyFunnelMetrics { get; set; } = null!;
    public DbSet<DailyProductMetric> DailyProductMetrics { get; set; } = null!;
    public DbSet<DailySearchMetric> DailySearchMetrics { get; set; } = null!;
    public DbSet<DailyBannerMetric> DailyBannerMetrics { get; set; } = null!;
    public DbSet<DailyWebVital> DailyWebVitals { get; set; } = null!;
    public DbSet<DailyCampaignMetric> DailyCampaignMetrics { get; set; } = null!;
    public DbSet<DailyUserMetric> DailyUserMetrics { get; set; } = null!;
    public DbSet<DailyCheckoutStepMetric> DailyCheckoutStepMetrics { get; set; } = null!;
    public DbSet<DailyCheckoutFrictionMetric> DailyCheckoutFrictionMetrics { get; set; } = null!;
    public DbSet<DailyFilterGapMetric> DailyFilterGapMetrics { get; set; } = null!;
    public DbSet<DailyPricingStrategyMetric> DailyPricingStrategyMetrics { get; set; } = null!;
    public DbSet<DailyPromoMetric> DailyPromoMetrics { get; set; } = null!;
    public DbSet<BehaviorGoal> BehaviorGoals { get; set; } = null!;

    public ActivityDbContext(DbContextOptions<ActivityDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new UserActivityConfiguration());
        modelBuilder.ApplyConfiguration(new UserAnonymousLinkConfiguration());
        modelBuilder.ApplyConfiguration(new VisitorProfileConfiguration());
        modelBuilder.ApplyConfiguration(new DailyFunnelMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyProductMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailySearchMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyBannerMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyWebVitalConfiguration());
        modelBuilder.ApplyConfiguration(new DailyCampaignMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyUserMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyCheckoutStepMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyCheckoutFrictionMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyFilterGapMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyPricingStrategyMetricConfiguration());
        modelBuilder.ApplyConfiguration(new DailyPromoMetricConfiguration());
        modelBuilder.ApplyConfiguration(new BehaviorGoalConfiguration());
    }
}
