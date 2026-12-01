/*
 * Monthly Range Partitioning & Zero-Lock Retention Script for dbo.UserActivities (SQL Server)
 *
 * Run during a maintenance window on production SQL Server (Standard/Enterprise/Azure SQL)
 * once UserActivities grows large. Partitioning by OccurredAtUtc lets you drop or archive
 * >90-day partitions instantaneously via TRUNCATE TABLE ... WITH (PARTITIONS (...))
 * and MERGE RANGE without table locks or transaction log bloat.
 */

-- 1. Create monthly partition function (extend boundary dates as needed)
IF NOT EXISTS (SELECT 1 FROM sys.partition_functions WHERE name = N'PF_UserActivities_Monthly')
BEGIN
    CREATE PARTITION FUNCTION PF_UserActivities_Monthly (datetime2(7))
    AS RANGE RIGHT FOR VALUES (
        '2026-01-01', '2026-02-01', '2026-03-01', '2026-04-01',
        '2026-05-01', '2026-06-01', '2026-07-01', '2026-08-01',
        '2026-09-01', '2026-10-01', '2026-11-01', '2026-12-01',
        '2027-01-01', '2027-02-01', '2027-03-01', '2027-04-01',
        '2027-05-01', '2027-06-01', '2027-07-01', '2027-08-01',
        '2027-09-01', '2027-10-01', '2027-11-01', '2027-12-01'
    );
END;
GO

-- 2. Create partition scheme mapped to PRIMARY (or dedicated filegroups per quarter/month)
IF NOT EXISTS (SELECT 1 FROM sys.partition_schemes WHERE name = N'PS_UserActivities_Monthly')
BEGIN
    CREATE PARTITION SCHEME PS_UserActivities_Monthly
    AS PARTITION PF_UserActivities_Monthly
    ALL TO ([PRIMARY]);
END;
GO

-- 3. Align clustered key on (OccurredAtUtc, Id) and aligned indexes on PS_UserActivities_Monthly.
--    Note: SQL Server requires the partitioning column (OccurredAtUtc) in every aligned unique index.
--    Rebuild indexes onto PS_UserActivities_Monthly during a maintenance window:
/*
ALTER TABLE dbo.UserActivities DROP CONSTRAINT PK_UserActivities;
ALTER TABLE dbo.UserActivities
    ADD CONSTRAINT PK_UserActivities PRIMARY KEY CLUSTERED (OccurredAtUtc, Id)
    ON PS_UserActivities_Monthly (OccurredAtUtc);

DROP INDEX UX_UserActivities_EventId ON dbo.UserActivities;
CREATE UNIQUE NONCLUSTERED INDEX UX_UserActivities_EventId
    ON dbo.UserActivities (EventId, OccurredAtUtc)
    WITH (IGNORE_DUP_KEY = ON)
    ON PS_UserActivities_Monthly (OccurredAtUtc);
*/

-- 4. Monthly maintenance job snippet: pre-create next month's boundary & drop >90-day partition
/*
DECLARE @NextMonthBoundary datetime2(7) = DATEADD(MONTH, 2, DATEFROMPARTS(YEAR(SYSUTCDATETIME()), MONTH(SYSUTCDATETIME()), 1));
IF NOT EXISTS (
    SELECT 1
    FROM sys.partition_range_values prv
    INNER JOIN sys.partition_functions pf ON pf.function_id = prv.function_id
    WHERE pf.name = N'PF_UserActivities_Monthly'
      AND prv.value = @NextMonthBoundary
)
BEGIN
    ALTER PARTITION SCHEME PS_UserActivities_Monthly NEXT USED [PRIMARY];
    ALTER PARTITION FUNCTION PF_UserActivities_Monthly () SPLIT RANGE (@NextMonthBoundary);
END;

-- Drop expired partitions older than 90 days instantaneously (zero table locks):
DECLARE @CutoffBoundary datetime2(7) = DATEADD(MONTH, -3, DATEFROMPARTS(YEAR(SYSUTCDATETIME()), MONTH(SYSUTCDATETIME()), 1));
DECLARE @ExpiredPartition int = $PARTITION.PF_UserActivities_Monthly(@CutoffBoundary) - 1;
IF @ExpiredPartition >= 1
BEGIN
    TRUNCATE TABLE dbo.UserActivities WITH (PARTITIONS (1 TO @ExpiredPartition));
END;
*/
