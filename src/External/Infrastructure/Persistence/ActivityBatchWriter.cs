using System.Data;
using System.Text.Json;
using Application.Common;
using Application.Interfaces;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Persistence;

/// <summary>
/// High-throughput, idempotent batch writer for UserActivities, VisitorProfiles, and UserAnonymousLinks.
/// Uses SqlBulkCopy + single set-based OPENJSON MERGE statements on SQL Server and falls back cleanly
/// to EF Core batching on SQLite/InMemory. Always executes against a pooled ActivityDbContext isolated
/// from Order/Basket transactions.
/// </summary>
public sealed class ActivityBatchWriter : IActivityBatchWriter
{
    private readonly IDbContextFactory<ActivityDbContext> _dbContextFactory;
    private readonly ILogger<ActivityBatchWriter> _logger;
    private readonly IIdentityStitchQueue? _identityStitchQueue;

    public ActivityBatchWriter(
        IDbContextFactory<ActivityDbContext> dbContextFactory,
        ILogger<ActivityBatchWriter> logger,
        IIdentityStitchQueue? identityStitchQueue = null)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
        _identityStitchQueue = identityStitchQueue;
    }

    public async Task<int> WriteBatchAsync(IReadOnlyList<ActivityRecord> records, CancellationToken cancellationToken = default)
    {
        if (records == null || records.Count == 0)
            return 0;

        // Deduplicate retries within the same in-memory chunk before hitting the DB.
        var deduped = new List<ActivityRecord>(records.Count);
        var seenEventIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in records)
        {
            if (seenEventIds.Add(record.EventId))
                deduped.Add(record);
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var written = db.Database.IsSqlServer()
            ? await WriteWithSqlBulkCopyAsync(db, deduped, cancellationToken)
            : await WriteWithEfCoreFallbackAsync(db, deduped, cancellationToken);

        var profileAggregates = BuildVisitorProfilePayloads(deduped);
        if (profileAggregates.Count > 0)
        {
            await UpsertVisitorProfilesAsync(db, profileAggregates, cancellationToken);
        }

        var stitchLinks = deduped
            .Where(r => !string.IsNullOrWhiteSpace(r.AnonymousId) && !string.IsNullOrWhiteSpace(r.UserId))
            .GroupBy(r => (AnonymousId: r.AnonymousId!, UserId: r.UserId!))
            .Select(g => new LinkMergePayload(
                g.Key.AnonymousId,
                g.Key.UserId,
                g.Min(x => x.OccurredAtUtc),
                g.Max(x => x.ReceivedAtUtc)))
            .ToList();

        if (stitchLinks.Count > 0)
        {
            await UpsertAnonymousLinksAsync(db, stitchLinks, cancellationToken);

            // Queue asynchronous retroactive stitching for past UserActivities & DailyUserMetrics.
            if (_identityStitchQueue != null)
            {
                foreach (var link in stitchLinks)
                {
                    _identityStitchQueue.TryEnqueue(new IdentityStitchJob(link.AnonymousId, link.UserId, link.LastSeenAtUtc));
                }
            }
        }

        return written;
    }

    private sealed record LinkMergePayload(
        string AnonymousId,
        string UserId,
        DateTime FirstSeenAtUtc,
        DateTime LastSeenAtUtc);

    private sealed record VisitorProfileMergePayload(
        string AnonymousId,
        string? LinkedUserId,
        DateTime FirstSeenAtUtc,
        DateTime LastSeenAtUtc,
        string? LastIpAddress,
        string? LastIpMasked,
        string? LastDeviceType,
        string? LastUserAgentFamily,
        string? LastViewport,
        string? LastLanguage,
        string? LastTimezone,
        string? FirstReferrer,
        string? FirstLandingPath,
        string? LastPath,
        string? FirstUtmSource,
        string? FirstUtmMedium,
        string? FirstUtmCampaign,
        string? LastUtmSource,
        string? LastUtmCampaign,
        int SessionCount,
        int EventCount);

    private static List<VisitorProfileMergePayload> BuildVisitorProfilePayloads(IReadOnlyList<ActivityRecord> records)
    {
        return records
            .Where(r => !string.IsNullOrWhiteSpace(r.AnonymousId))
            .GroupBy(r => r.AnonymousId!.Trim(), StringComparer.Ordinal)
            .Select(g =>
            {
                var orderedAsc = g.OrderBy(x => x.OccurredAtUtc).ToList();
                var orderedDesc = g.OrderByDescending(x => x.OccurredAtUtc).ToList();
                var distinctSessions = g
                    .Where(x => !string.IsNullOrWhiteSpace(x.SessionId))
                    .Select(x => x.SessionId!)
                    .Distinct(StringComparer.Ordinal)
                    .Count();

                return new VisitorProfileMergePayload(
                    AnonymousId: g.Key,
                    LinkedUserId: orderedDesc.Select(x => x.UserId).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    FirstSeenAtUtc: orderedAsc[0].OccurredAtUtc,
                    LastSeenAtUtc: orderedDesc[0].OccurredAtUtc,
                    LastIpAddress: orderedDesc.Select(x => x.IpAddress).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastIpMasked: orderedDesc.Select(x => x.IpMasked).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastDeviceType: orderedDesc.Select(x => x.DeviceType).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastUserAgentFamily: orderedDesc.Select(x => x.UserAgentFamily).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastViewport: orderedDesc.Select(x => x.Viewport).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastLanguage: orderedDesc.Select(x => x.Language).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastTimezone: orderedDesc.Select(x => x.Timezone).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    FirstReferrer: orderedAsc.Select(x => x.Referrer).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    FirstLandingPath: orderedAsc.Select(x => x.LandingPath ?? x.Path).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastPath: orderedDesc.Select(x => x.Path).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    FirstUtmSource: orderedAsc.Select(x => x.UtmSource).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    FirstUtmMedium: orderedAsc.Select(x => x.UtmMedium).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    FirstUtmCampaign: orderedAsc.Select(x => x.UtmCampaign).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastUtmSource: orderedDesc.Select(x => x.UtmSource).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    LastUtmCampaign: orderedDesc.Select(x => x.UtmCampaign).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                    SessionCount: Math.Max(distinctSessions, 1),
                    EventCount: g.Count());
            })
            .ToList();
    }

    private async Task UpsertVisitorProfilesAsync(
        ActivityDbContext db,
        IReadOnlyList<VisitorProfileMergePayload> profiles,
        CancellationToken cancellationToken)
    {
        try
        {
            if (db.Database.IsSqlServer())
            {
                const string mergeSql = """
                    MERGE dbo.VisitorProfiles AS target
                    USING (
                        SELECT
                            AnonymousId,
                            LinkedUserId,
                            CAST(FirstSeenAtUtc AS datetime2) AS FirstSeenAtUtc,
                            CAST(LastSeenAtUtc AS datetime2) AS LastSeenAtUtc,
                            LastIpAddress,
                            LastIpMasked,
                            LastDeviceType,
                            LastUserAgentFamily,
                            LastViewport,
                            LastLanguage,
                            LastTimezone,
                            FirstReferrer,
                            FirstLandingPath,
                            LastPath,
                            FirstUtmSource,
                            FirstUtmMedium,
                            FirstUtmCampaign,
                            LastUtmSource,
                            LastUtmCampaign,
                            SessionCount,
                            EventCount
                        FROM OPENJSON(@p0)
                        WITH (
                            AnonymousId nvarchar(100) '$.AnonymousId',
                            LinkedUserId nvarchar(150) '$.LinkedUserId',
                            FirstSeenAtUtc datetimeoffset '$.FirstSeenAtUtc',
                            LastSeenAtUtc datetimeoffset '$.LastSeenAtUtc',
                            LastIpAddress nvarchar(45) '$.LastIpAddress',
                            LastIpMasked nvarchar(64) '$.LastIpMasked',
                            LastDeviceType nvarchar(20) '$.LastDeviceType',
                            LastUserAgentFamily nvarchar(64) '$.LastUserAgentFamily',
                            LastViewport nvarchar(32) '$.LastViewport',
                            LastLanguage nvarchar(32) '$.LastLanguage',
                            LastTimezone nvarchar(64) '$.LastTimezone',
                            FirstReferrer nvarchar(500) '$.FirstReferrer',
                            FirstLandingPath nvarchar(500) '$.FirstLandingPath',
                            LastPath nvarchar(500) '$.LastPath',
                            FirstUtmSource nvarchar(100) '$.FirstUtmSource',
                            FirstUtmMedium nvarchar(100) '$.FirstUtmMedium',
                            FirstUtmCampaign nvarchar(150) '$.FirstUtmCampaign',
                            LastUtmSource nvarchar(100) '$.LastUtmSource',
                            LastUtmCampaign nvarchar(150) '$.LastUtmCampaign',
                            SessionCount int '$.SessionCount',
                            EventCount int '$.EventCount'
                        )
                    ) AS source
                    ON target.AnonymousId = source.AnonymousId
                    WHEN MATCHED THEN
                        UPDATE SET
                            LinkedUserId = COALESCE(source.LinkedUserId, target.LinkedUserId),
                            FirstSeenAtUtc = CASE WHEN source.FirstSeenAtUtc < target.FirstSeenAtUtc THEN source.FirstSeenAtUtc ELSE target.FirstSeenAtUtc END,
                            LastSeenAtUtc = CASE WHEN source.LastSeenAtUtc > target.LastSeenAtUtc THEN source.LastSeenAtUtc ELSE target.LastSeenAtUtc END,
                            LastIpAddress = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastIpAddress, target.LastIpAddress) ELSE target.LastIpAddress END,
                            LastIpMasked = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastIpMasked, target.LastIpMasked) ELSE target.LastIpMasked END,
                            LastDeviceType = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastDeviceType, target.LastDeviceType) ELSE target.LastDeviceType END,
                            LastUserAgentFamily = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastUserAgentFamily, target.LastUserAgentFamily) ELSE target.LastUserAgentFamily END,
                            LastViewport = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastViewport, target.LastViewport) ELSE target.LastViewport END,
                            LastLanguage = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastLanguage, target.LastLanguage) ELSE target.LastLanguage END,
                            LastTimezone = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastTimezone, target.LastTimezone) ELSE target.LastTimezone END,
                            FirstReferrer = COALESCE(target.FirstReferrer, source.FirstReferrer),
                            FirstLandingPath = COALESCE(target.FirstLandingPath, source.FirstLandingPath),
                            LastPath = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastPath, target.LastPath) ELSE target.LastPath END,
                            FirstUtmSource = COALESCE(target.FirstUtmSource, source.FirstUtmSource),
                            FirstUtmMedium = COALESCE(target.FirstUtmMedium, source.FirstUtmMedium),
                            FirstUtmCampaign = COALESCE(target.FirstUtmCampaign, source.FirstUtmCampaign),
                            LastUtmSource = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastUtmSource, target.LastUtmSource) ELSE target.LastUtmSource END,
                            LastUtmCampaign = CASE WHEN source.LastSeenAtUtc >= target.LastSeenAtUtc THEN COALESCE(source.LastUtmCampaign, target.LastUtmCampaign) ELSE target.LastUtmCampaign END,
                            TotalSessions = target.TotalSessions + source.SessionCount,
                            TotalEvents = target.TotalEvents + source.EventCount
                    WHEN NOT MATCHED THEN
                        INSERT (
                            AnonymousId, LinkedUserId, FirstSeenAtUtc, LastSeenAtUtc,
                            LastIpAddress, LastIpMasked, LastDeviceType, LastUserAgentFamily,
                            LastViewport, LastLanguage, LastTimezone,
                            FirstReferrer, FirstLandingPath, LastPath,
                            FirstUtmSource, FirstUtmMedium, FirstUtmCampaign,
                            LastUtmSource, LastUtmCampaign,
                            TotalSessions, TotalEvents
                        )
                        VALUES (
                            source.AnonymousId, source.LinkedUserId, source.FirstSeenAtUtc, source.LastSeenAtUtc,
                            source.LastIpAddress, source.LastIpMasked, source.LastDeviceType, source.LastUserAgentFamily,
                            source.LastViewport, source.LastLanguage, source.LastTimezone,
                            source.FirstReferrer, source.FirstLandingPath, source.LastPath,
                            source.FirstUtmSource, source.FirstUtmMedium, source.FirstUtmCampaign,
                            source.LastUtmSource, source.LastUtmCampaign,
                            source.SessionCount, source.EventCount
                        );
                    """;

                var json = JsonSerializer.Serialize(profiles);
                await db.Database.ExecuteSqlRawAsync(mergeSql, new object[] { json }, cancellationToken);
                return;
            }

            var anonIds = profiles.Select(p => p.AnonymousId).ToList();
            var existing = await db.VisitorProfiles
                .AsTracking()
                .Where(p => anonIds.Contains(p.AnonymousId))
                .ToListAsync(cancellationToken);

            var existingMap = existing.ToDictionary(p => p.AnonymousId, StringComparer.Ordinal);
            foreach (var p in profiles)
            {
                if (existingMap.TryGetValue(p.AnonymousId, out var current))
                {
                    if (!string.IsNullOrWhiteSpace(p.LinkedUserId))
                        current.LinkedUserId = p.LinkedUserId;
                    if (p.FirstSeenAtUtc < current.FirstSeenAtUtc)
                        current.FirstSeenAtUtc = p.FirstSeenAtUtc;
                    if (p.LastSeenAtUtc >= current.LastSeenAtUtc)
                    {
                        current.LastSeenAtUtc = p.LastSeenAtUtc;
                        current.LastIpAddress = p.LastIpAddress ?? current.LastIpAddress;
                        current.LastIpMasked = p.LastIpMasked ?? current.LastIpMasked;
                        current.LastDeviceType = p.LastDeviceType ?? current.LastDeviceType;
                        current.LastUserAgentFamily = p.LastUserAgentFamily ?? current.LastUserAgentFamily;
                        current.LastViewport = p.LastViewport ?? current.LastViewport;
                        current.LastLanguage = p.LastLanguage ?? current.LastLanguage;
                        current.LastTimezone = p.LastTimezone ?? current.LastTimezone;
                        current.LastPath = p.LastPath ?? current.LastPath;
                        current.LastUtmSource = p.LastUtmSource ?? current.LastUtmSource;
                        current.LastUtmCampaign = p.LastUtmCampaign ?? current.LastUtmCampaign;
                    }
                    current.FirstReferrer ??= p.FirstReferrer;
                    current.FirstLandingPath ??= p.FirstLandingPath;
                    current.FirstUtmSource ??= p.FirstUtmSource;
                    current.FirstUtmMedium ??= p.FirstUtmMedium;
                    current.FirstUtmCampaign ??= p.FirstUtmCampaign;
                    current.TotalSessions += p.SessionCount;
                    current.TotalEvents += p.EventCount;
                }
                else
                {
                    await db.VisitorProfiles.AddAsync(new VisitorProfile
                    {
                        AnonymousId = p.AnonymousId,
                        LinkedUserId = p.LinkedUserId,
                        FirstSeenAtUtc = p.FirstSeenAtUtc,
                        LastSeenAtUtc = p.LastSeenAtUtc,
                        LastIpAddress = p.LastIpAddress,
                        LastIpMasked = p.LastIpMasked,
                        LastDeviceType = p.LastDeviceType,
                        LastUserAgentFamily = p.LastUserAgentFamily,
                        LastViewport = p.LastViewport,
                        LastLanguage = p.LastLanguage,
                        LastTimezone = p.LastTimezone,
                        FirstReferrer = p.FirstReferrer,
                        FirstLandingPath = p.FirstLandingPath,
                        LastPath = p.LastPath,
                        FirstUtmSource = p.FirstUtmSource,
                        FirstUtmMedium = p.FirstUtmMedium,
                        FirstUtmCampaign = p.FirstUtmCampaign,
                        LastUtmSource = p.LastUtmSource,
                        LastUtmCampaign = p.LastUtmCampaign,
                        TotalSessions = p.SessionCount,
                        TotalEvents = p.EventCount
                    }, cancellationToken);
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to upsert {Count} visitor profile(s).", profiles.Count);
        }
    }

    private async Task<int> WriteWithSqlBulkCopyAsync(
        ActivityDbContext db,
        IReadOnlyList<ActivityRecord> records,
        CancellationToken cancellationToken)
    {
        var table = BuildBulkCopyTable(records);
        var connectionString = db.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            return await WriteWithEfCoreFallbackAsync(db, records, cancellationToken);

        await using var sqlConnection = new SqlConnection(connectionString);
        await sqlConnection.OpenAsync(cancellationToken);

        using var bulkCopy = new SqlBulkCopy(sqlConnection)
        {
            DestinationTableName = "dbo.UserActivities",
            BatchSize = Math.Min(records.Count, 500),
            BulkCopyTimeout = 30
        };

        foreach (DataColumn column in table.Columns)
        {
            bulkCopy.ColumnMappings.Add(column.ColumnName, column.ColumnName);
        }

        await bulkCopy.WriteToServerAsync(table, cancellationToken);
        return records.Count;
    }

    private static async Task<int> WriteWithEfCoreFallbackAsync(
        ActivityDbContext db,
        IReadOnlyList<ActivityRecord> records,
        CancellationToken cancellationToken)
    {
        var eventIds = records.Select(r => r.EventId).ToList();
        var existingEventIds = await db.UserActivities
            .AsNoTracking()
            .Where(x => eventIds.Contains(x.EventId))
            .Select(x => x.EventId)
            .ToListAsync(cancellationToken);

        var existingSet = new HashSet<string>(existingEventIds, StringComparer.OrdinalIgnoreCase);

        var newEntities = new List<UserActivity>(records.Count);
        foreach (var r in records)
        {
            if (existingSet.Contains(r.EventId))
                continue;

            newEntities.Add(ToEntity(r));
        }

        if (newEntities.Count == 0)
            return 0;

        var prevAutoDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        try
        {
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            await db.UserActivities.AddRangeAsync(newEntities, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return newEntities.Count;
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = prevAutoDetect;
        }
    }

    private async Task UpsertAnonymousLinksAsync(
        ActivityDbContext db,
        IReadOnlyList<LinkMergePayload> links,
        CancellationToken cancellationToken)
    {
        try
        {
            if (db.Database.IsSqlServer())
            {
                const string mergeSql = """
                    MERGE dbo.UserAnonymousLinks AS target
                    USING (
                        SELECT
                            AnonymousId,
                            UserId,
                            CAST(FirstSeenAtUtc AS datetime2) AS FirstSeenAtUtc,
                            CAST(LastSeenAtUtc AS datetime2) AS LastSeenAtUtc
                        FROM OPENJSON(@p0)
                        WITH (
                            AnonymousId nvarchar(100) '$.AnonymousId',
                            UserId nvarchar(150) '$.UserId',
                            FirstSeenAtUtc datetimeoffset '$.FirstSeenAtUtc',
                            LastSeenAtUtc datetimeoffset '$.LastSeenAtUtc'
                        )
                    ) AS source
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

                var json = JsonSerializer.Serialize(links);
                await db.Database.ExecuteSqlRawAsync(mergeSql, new object[] { json }, cancellationToken);
                return;
            }

            var anonIds = links.Select(l => l.AnonymousId).Distinct().ToList();
            var existing = await db.UserAnonymousLinks
                .AsTracking()
                .Where(x => anonIds.Contains(x.AnonymousId))
                .ToListAsync(cancellationToken);

            var existingMap = existing.ToDictionary(
                x => (x.AnonymousId, x.UserId),
                x => x);

            foreach (var link in links)
            {
                if (existingMap.TryGetValue((link.AnonymousId, link.UserId), out var current))
                {
                    if (link.LastSeenAtUtc > current.LastSeenAtUtc)
                        current.LastSeenAtUtc = link.LastSeenAtUtc;
                }
                else
                {
                    var created = new UserAnonymousLink
                    {
                        AnonymousId = link.AnonymousId,
                        UserId = link.UserId,
                        FirstSeenAtUtc = link.FirstSeenAtUtc,
                        LastSeenAtUtc = link.LastSeenAtUtc
                    };
                    await db.UserAnonymousLinks.AddAsync(created, cancellationToken);
                    existingMap[(link.AnonymousId, link.UserId)] = created;
                }
            }

            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to upsert {Count} anonymous-to-user identity link(s).", links.Count);
        }
    }

    private static UserActivity ToEntity(ActivityRecord r) => new()
    {
        EventId = r.EventId,
        EventType = r.EventType,
        Action = r.EventType,
        Platform = r.Platform,
        UserId = r.UserId,
        AnonymousId = r.AnonymousId,
        SessionId = r.SessionId,
        EntityType = r.EntityType,
        EntityId = r.EntityId,
        DeviceType = r.DeviceType,
        Value = r.Value,
        Quantity = r.Quantity,
        Path = r.Path,
        UtmSource = r.UtmSource,
        UtmMedium = r.UtmMedium,
        UtmCampaign = r.UtmCampaign,
        UtmContent = r.UtmContent,
        UtmTerm = r.UtmTerm,
        Viewport = r.Viewport,
        Referrer = r.Referrer,
        IpAddress = ActivityEventNormalizer.NormalizeIpAddress(r.IpAddress),
        IpMasked = r.IpMasked ?? ActivityEventNormalizer.MaskIpAddress(r.IpAddress),
        IpHash = r.IpHash,
        UserAgentFamily = r.UserAgentFamily,
        OccurredAtUtc = r.OccurredAtUtc,
        ReceivedAtUtc = r.ReceivedAtUtc,
        MetadataJson = r.MetadataJson,
        CreatedTime = r.ReceivedAtUtc,
        ModifiedTime = r.ReceivedAtUtc,
        ModifiedBy = string.Empty,
        IsDeleted = false
    };

    private static DataTable BuildBulkCopyTable(IReadOnlyList<ActivityRecord> records)
    {
        var table = new DataTable("UserActivities");
        table.Columns.Add("EventId", typeof(string));
        table.Columns.Add("EventType", typeof(string));
        table.Columns.Add("UserId", typeof(string));
        table.Columns.Add("AnonymousId", typeof(string));
        table.Columns.Add("SessionId", typeof(string));
        table.Columns.Add("Platform", typeof(string));
        table.Columns.Add("Action", typeof(string));
        table.Columns.Add("EntityType", typeof(string));
        table.Columns.Add("EntityId", typeof(string));
        table.Columns.Add("DeviceType", typeof(string));
        table.Columns.Add("Value", typeof(decimal));
        table.Columns.Add("Quantity", typeof(int));
        table.Columns.Add("Path", typeof(string));
        table.Columns.Add("Method", typeof(string));
        table.Columns.Add("StatusCode", typeof(int));
        table.Columns.Add("UtmSource", typeof(string));
        table.Columns.Add("UtmMedium", typeof(string));
        table.Columns.Add("UtmCampaign", typeof(string));
        table.Columns.Add("UtmContent", typeof(string));
        table.Columns.Add("UtmTerm", typeof(string));
        table.Columns.Add("Viewport", typeof(string));
        table.Columns.Add("Referrer", typeof(string));
        table.Columns.Add("IpAddress", typeof(string));
        table.Columns.Add("IpMasked", typeof(string));
        table.Columns.Add("IpHash", typeof(string));
        table.Columns.Add("UserAgent", typeof(string));
        table.Columns.Add("UserAgentFamily", typeof(string));
        table.Columns.Add("OccurredAtUtc", typeof(DateTime));
        table.Columns.Add("ReceivedAtUtc", typeof(DateTime));
        table.Columns.Add("MetadataJson", typeof(string));
        table.Columns.Add("CreatedTime", typeof(DateTime));
        table.Columns.Add("ModifiedTime", typeof(DateTime));
        table.Columns.Add("CreatedBy", typeof(string));
        table.Columns.Add("ModifiedBy", typeof(string));
        table.Columns.Add("IsDeleted", typeof(bool));

        foreach (var r in records)
        {
            var normalizedIp = ActivityEventNormalizer.NormalizeIpAddress(r.IpAddress);
            var maskedIp = r.IpMasked ?? ActivityEventNormalizer.MaskIpAddress(normalizedIp);

            table.Rows.Add(
                r.EventId,
                r.EventType,
                (object?)r.UserId ?? DBNull.Value,
                (object?)r.AnonymousId ?? DBNull.Value,
                (object?)r.SessionId ?? DBNull.Value,
                r.Platform,
                r.EventType,
                (object?)r.EntityType ?? DBNull.Value,
                (object?)r.EntityId ?? DBNull.Value,
                (object?)r.DeviceType ?? DBNull.Value,
                (object?)r.Value ?? DBNull.Value,
                (object?)r.Quantity ?? DBNull.Value,
                (object?)r.Path ?? DBNull.Value,
                DBNull.Value,
                DBNull.Value,
                (object?)r.UtmSource ?? DBNull.Value,
                (object?)r.UtmMedium ?? DBNull.Value,
                (object?)r.UtmCampaign ?? DBNull.Value,
                (object?)r.UtmContent ?? DBNull.Value,
                (object?)r.UtmTerm ?? DBNull.Value,
                (object?)r.Viewport ?? DBNull.Value,
                (object?)r.Referrer ?? DBNull.Value,
                (object?)normalizedIp ?? DBNull.Value,
                (object?)maskedIp ?? DBNull.Value,
                (object?)r.IpHash ?? DBNull.Value,
                DBNull.Value, // Raw User-Agent is replaced by UserAgentFamily
                (object?)r.UserAgentFamily ?? DBNull.Value,
                r.OccurredAtUtc,
                r.ReceivedAtUtc,
                (object?)r.MetadataJson ?? DBNull.Value,
                r.ReceivedAtUtc,
                r.ReceivedAtUtc,
                DBNull.Value,
                string.Empty,
                false);
        }

        return table;
    }
}
