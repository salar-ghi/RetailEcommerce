using System.Data;
using Application.Common;
using Application.Interfaces;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Persistence;

/// <summary>
/// High-throughput, idempotent batch writer for UserActivities and UserAnonymousLinks.
/// Uses SqlBulkCopy on SQL Server (paired with IGNORE_DUP_KEY = ON on UX_UserActivities_EventId)
/// and falls back to AutoDetectChangesEnabled=false EF Core AddRangeAsync on SQLite/InMemory.
/// Always executes against a pooled ActivityDbContext isolated from Order/Basket transactions.
/// </summary>
public sealed class ActivityBatchWriter : IActivityBatchWriter
{
    private readonly IDbContextFactory<ActivityDbContext> _dbContextFactory;
    private readonly ILogger<ActivityBatchWriter> _logger;

    public ActivityBatchWriter(
        IDbContextFactory<ActivityDbContext> dbContextFactory,
        ILogger<ActivityBatchWriter> logger)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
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

        var stitchLinks = deduped
            .Where(r => r.IsIdentityStitch && !string.IsNullOrWhiteSpace(r.AnonymousId) && !string.IsNullOrWhiteSpace(r.UserId))
            .GroupBy(r => (AnonymousId: r.AnonymousId!, UserId: r.UserId!))
            .Select(g => (
                g.Key.AnonymousId,
                g.Key.UserId,
                FirstSeenAtUtc: g.Min(x => x.OccurredAtUtc),
                LastSeenAtUtc: g.Max(x => x.ReceivedAtUtc)))
            .ToList();

        if (stitchLinks.Count > 0)
        {
            await UpsertAnonymousLinksAsync(db, stitchLinks, cancellationToken);
        }

        return written;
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
        IReadOnlyList<(string AnonymousId, string UserId, DateTime FirstSeenAtUtc, DateTime LastSeenAtUtc)> links,
        CancellationToken cancellationToken)
    {
        try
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

                foreach (var link in links)
                {
                    await db.Database.ExecuteSqlRawAsync(
                        mergeSql,
                        new object[] { link.AnonymousId, link.UserId, link.FirstSeenAtUtc, link.LastSeenAtUtc },
                        cancellationToken);
                }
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
                DBNull.Value, // Raw IP PII is intentionally never stored by the batch pipeline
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
