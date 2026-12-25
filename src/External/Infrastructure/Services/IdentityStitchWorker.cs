using Application.Interfaces;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Services;

/// <summary>
/// Non-blocking BackgroundService that retroactively stitches anonymous visitor history
/// (UserAnonymousLinks, VisitorProfiles, UserActivities, DailyUserMetrics) to an
/// authenticated UserId without delaying login/signup or batch ingestion requests.
/// </summary>
public sealed class IdentityStitchWorker : BackgroundService, IIdentityStitchProcessor
{
    public const int BackfillLookbackDays = 90;
    public const int RollupLookbackDays = 30;
    public const int BackfillBatchSize = 5000;

    private readonly IIdentityStitchQueue _queue;
    private readonly IDbContextFactory<ActivityDbContext> _dbContextFactory;
    private readonly IActivityRollupService? _rollupService;
    private readonly IActivityAnalyticsCache? _analyticsCache;
    private readonly ILogger<IdentityStitchWorker> _logger;

    public IdentityStitchWorker(
        IIdentityStitchQueue queue,
        IDbContextFactory<ActivityDbContext> dbContextFactory,
        ILogger<IdentityStitchWorker> logger,
        IActivityRollupService? rollupService = null,
        IActivityAnalyticsCache? analyticsCache = null)
    {
        _queue = queue;
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _rollupService = rollupService;
        _analyticsCache = analyticsCache;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await ProcessJobAsync(job, stoppingToken);
                    _queue.RecordProcessed();
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "IdentityStitchWorker failed to stitch anonymousId '{AnonymousId}' to userId '{UserId}'.",
                        job.AnonymousId,
                        job.UserId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal graceful shutdown
        }
    }

    public async Task ProcessJobAsync(IdentityStitchJob job, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(job.AnonymousId) || string.IsNullOrWhiteSpace(job.UserId))
            return;

        var anonId = job.AnonymousId.Trim();
        var userId = job.UserId.Trim();
        var linkedAtUtc = job.LinkedAtUtc.Kind == DateTimeKind.Utc
            ? job.LinkedAtUtc
            : job.LinkedAtUtc.ToUniversalTime();

        var backfillCutoff = DateTime.UtcNow.AddDays(-BackfillLookbackDays);
        var rollupCutoff = DateTime.UtcNow.Date.AddDays(-RollupLookbackDays);

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        // 1. Upsert UserAnonymousLinks(AnonymousId, UserId)
        await UpsertSingleLinkAsync(db, anonId, userId, linkedAtUtc, cancellationToken);

        // 2. Update VisitorProfiles setting LinkedUserId = UserId
        await db.VisitorProfiles
            .Where(p => p.AnonymousId == anonId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(p => p.LinkedUserId, userId)
                    .SetProperty(p => p.LastSeenAtUtc, p => linkedAtUtc > p.LastSeenAtUtc ? linkedAtUtc : p.LastSeenAtUtc),
                cancellationToken);

        // 3. Backfill historical UserActivities where UserId IS NULL within the last 90 days
        if (db.Database.IsSqlServer())
        {
            const string backfillSql = """
                UPDATE TOP (5000) dbo.UserActivities
                SET UserId = @p0
                WHERE AnonymousId = @p1
                  AND UserId IS NULL
                  AND OccurredAtUtc >= DATEADD(day, -90, GETUTCDATE());
                """;

            while (!cancellationToken.IsCancellationRequested)
            {
                var updated = await db.Database.ExecuteSqlRawAsync(
                    backfillSql,
                    new object[] { userId, anonId },
                    cancellationToken);

                if (updated < BackfillBatchSize)
                    break;
            }
        }
        else
        {
            await db.UserActivities
                .Where(a => a.AnonymousId == anonId && a.UserId == null && a.OccurredAtUtc >= backfillCutoff)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(a => a.UserId, userId),
                    cancellationToken);
        }

        // 4. Reconcile DailyUserMetrics rows for distinct active dates in the last 30 days
        var metricDatesFromSummary = await db.DailyUserMetrics
            .AsNoTracking()
            .Where(m => m.AnonymousId == anonId && m.IsAnonymous && m.MetricDateUtc >= rollupCutoff)
            .Select(m => m.MetricDateUtc)
            .Distinct()
            .ToListAsync(cancellationToken);

        var activityDates = await db.UserActivities
            .AsNoTracking()
            .Where(a => !a.IsDeleted && a.AnonymousId == anonId && a.OccurredAtUtc >= rollupCutoff)
            .Select(a => a.OccurredAtUtc.Date)
            .Distinct()
            .ToListAsync(cancellationToken);

        var allDates = metricDatesFromSummary
            .Select(d => DateTime.SpecifyKind(d.Date, DateTimeKind.Utc))
            .Concat(activityDates.Select(d => DateTime.SpecifyKind(d.Date, DateTimeKind.Utc)))
            .Distinct()
            .OrderBy(d => d)
            .ToList();

        var activityDateSet = activityDates
            .Select(d => DateTime.SpecifyKind(d.Date, DateTimeKind.Utc))
            .ToHashSet();

        foreach (var day in allDates)
        {
            if (_rollupService != null && activityDateSet.Contains(day))
            {
                await _rollupService.AggregateDateAsync(day, cancellationToken);
            }
            else
            {
                await MergeDailyUserMetricRowsDirectlyAsync(db, day, anonId, userId, cancellationToken);
            }
        }

        _analyticsCache?.Invalidate();
    }

    private static async Task UpsertSingleLinkAsync(
        ActivityDbContext db,
        string anonId,
        string userId,
        DateTime linkedAtUtc,
        CancellationToken cancellationToken)
    {
        if (db.Database.IsSqlServer())
        {
            const string mergeSql = """
                MERGE dbo.UserAnonymousLinks AS target
                USING (VALUES (@p0, @p1, @p2, @p3)) AS source (AnonymousId, UserId, FirstSeenAtUtc, LastSeenAtUtc)
                ON target.AnonymousId = source.AnonymousId AND target.UserId = source.UserId
                WHEN MATCHED THEN
                    UPDATE SET LastSeenAtUtc = CASE
                        WHEN source.LastSeenAtUtc > target.LastSeenAtUtc THEN source.LastSeenAtUtc
                        ELSE target.LastSeenAtUtc
                    END
                WHEN NOT MATCHED THEN
                    INSERT (AnonymousId, UserId, FirstSeenAtUtc, LastSeenAtUtc)
                    VALUES (source.AnonymousId, source.UserId, source.FirstSeenAtUtc, source.LastSeenAtUtc);
                """;

            await db.Database.ExecuteSqlRawAsync(
                mergeSql,
                new object[] { anonId, userId, linkedAtUtc, linkedAtUtc },
                cancellationToken);
            return;
        }

        var existing = await db.UserAnonymousLinks
            .AsTracking()
            .FirstOrDefaultAsync(x => x.AnonymousId == anonId && x.UserId == userId, cancellationToken);

        if (existing != null)
        {
            if (linkedAtUtc > existing.LastSeenAtUtc)
            {
                existing.LastSeenAtUtc = linkedAtUtc;
                await db.SaveChangesAsync(cancellationToken);
            }
            return;
        }

        await db.UserAnonymousLinks.AddAsync(new UserAnonymousLink
        {
            AnonymousId = anonId,
            UserId = userId,
            FirstSeenAtUtc = linkedAtUtc,
            LastSeenAtUtc = linkedAtUtc
        }, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task MergeDailyUserMetricRowsDirectlyAsync(
        ActivityDbContext db,
        DateTime dayStart,
        string anonId,
        string userId,
        CancellationToken cancellationToken)
    {
        var canonicalVisitorKey = $"u:{userId}";
        var anonRows = await db.DailyUserMetrics
            .AsTracking()
            .Where(m => m.MetricDateUtc == dayStart && m.AnonymousId == anonId && m.IsAnonymous)
            .ToListAsync(cancellationToken);

        if (anonRows.Count == 0)
            return;

        var target = await db.DailyUserMetrics
            .AsTracking()
            .FirstOrDefaultAsync(m => m.MetricDateUtc == dayStart && m.VisitorKey == canonicalVisitorKey, cancellationToken);

        var now = DateTime.UtcNow;
        if (target == null)
        {
            var first = anonRows[0];
            target = new DailyUserMetric
            {
                MetricDateUtc = dayStart,
                VisitorKey = canonicalVisitorKey,
                UserId = userId,
                AnonymousId = anonId,
                IsAnonymous = false,
                PrimaryDevice = first.PrimaryDevice,
                LastUtmSource = first.LastUtmSource,
                LastUtmCampaign = first.LastUtmCampaign,
                LastActiveAtUtc = first.LastActiveAtUtc,
                UpdatedAtUtc = now
            };
            await db.DailyUserMetrics.AddAsync(target, cancellationToken);
        }

        foreach (var row in anonRows)
        {
            target.SessionCount += row.SessionCount;
            target.TotalEvents += row.TotalEvents;
            target.ProductImpressions += row.ProductImpressions;
            target.ProductViews += row.ProductViews;
            target.AddToCartCount += row.AddToCartCount;
            target.CheckoutStartCount += row.CheckoutStartCount;
            target.PurchaseCount += row.PurchaseCount;
            target.TotalRevenue += row.TotalRevenue;
            target.ZeroResultSearches += row.ZeroResultSearches;
            target.CheckoutFrictionCount += row.CheckoutFrictionCount;
            target.PromoAttempts += row.PromoAttempts;
            target.LcpSumMs += row.LcpSumMs;
            target.LcpSampleCount += row.LcpSampleCount;
            if (string.IsNullOrWhiteSpace(target.AnonymousId))
                target.AnonymousId = anonId;
            if (row.LastActiveAtUtc >= target.LastActiveAtUtc)
            {
                target.LastActiveAtUtc = row.LastActiveAtUtc;
                if (!string.IsNullOrWhiteSpace(row.PrimaryDevice) && row.PrimaryDevice != "unknown")
                    target.PrimaryDevice = row.PrimaryDevice;
                if (!string.IsNullOrWhiteSpace(row.LastUtmSource))
                    target.LastUtmSource = row.LastUtmSource;
                if (!string.IsNullOrWhiteSpace(row.LastUtmCampaign))
                    target.LastUtmCampaign = row.LastUtmCampaign;
            }
            target.UpdatedAtUtc = now;
        }

        db.DailyUserMetrics.RemoveRange(anonRows);
        await db.SaveChangesAsync(cancellationToken);
    }
}
