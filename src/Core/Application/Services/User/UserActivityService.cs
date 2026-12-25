using Application.Common;
using Microsoft.Extensions.Configuration;

namespace Application.Services;

public class UserActivityService : IUserActivityService
{
    private const string DefaultIpHashSalt = "retail-ecommerce-activity-salt";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IActivityIngestionQueue _ingestionQueue;
    private readonly string _ipHashSalt;

    public UserActivityService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IActivityIngestionQueue? ingestionQueue = null,
        IConfiguration? configuration = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _ingestionQueue = ingestionQueue ?? new ActivityIngestionQueue();
        _ipHashSalt = configuration?["ActivityTracking:IpHashSalt"]
            ?? configuration?["Jwt:Key"]
            ?? DefaultIpHashSalt;
    }

    /// <summary>
    /// Non-blocking ingestion path (&lt; 1ms): validates, enforces server-side JWT identity,
    /// clamps OccurredAt drift, enriches IP hash &amp; UA family, and pushes into the bounded
    /// in-memory Channel&lt;ActivityRecord&gt; without awaiting any DB I/O.
    /// </summary>
    public ActivityBatchAcceptedResponse EnqueueBatch(ActivityBatchRequest request, ActivityRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var receivedAtUtc = context.ReceivedAtUtc.Kind == DateTimeKind.Utc
            ? context.ReceivedAtUtc
            : context.ReceivedAtUtc.ToUniversalTime();

        var platform = ActivityEventNormalizer.NormalizePlatform(request.Platform);
        var sessionId = ActivityEventNormalizer.Truncate(request.SessionId, 150);
        var anonymousId = ActivityEventNormalizer.Truncate(request.AnonymousId, 100);

        // Security: NEVER trust client-sent userId when unauthenticated.
        // Whenever a valid JWT is present, override userId strictly from the server claim.
        var authenticatedUserId = ActivityEventNormalizer.Truncate(context.AuthenticatedUserId, 150);

        var ipAddress = ActivityEventNormalizer.NormalizeIpAddress(context.RemoteIpAddress);
        var ipMasked = ActivityEventNormalizer.MaskIpAddress(ipAddress);
        var ipHash = ActivityEventNormalizer.ComputeRollingIpHash(ipAddress, receivedAtUtc, _ipHashSalt);
        var uaFamily = ActivityEventNormalizer.ParseUserAgentFamily(context.UserAgent);
        var ctx = request.Context;
        var deviceType = ActivityEventNormalizer.NormalizeDeviceType(ctx?.DeviceType, context.UserAgent);
        var viewport = ActivityEventNormalizer.Truncate(ctx?.Viewport, 32);
        var language = ActivityEventNormalizer.Truncate(ctx?.Language, 32);
        var landingPath = ActivityEventNormalizer.Truncate(ctx?.LandingPath, 500);
        var timezone = ActivityEventNormalizer.Truncate(ctx?.Timezone, 64);
        var referrer = ActivityEventNormalizer.Truncate(ctx?.Referrer, 500);
        var utmSource = ActivityEventNormalizer.Truncate(ctx?.UtmSource, 100);
        var utmMedium = ActivityEventNormalizer.Truncate(ctx?.UtmMedium, 100);
        var utmCampaign = ActivityEventNormalizer.Truncate(ctx?.UtmCampaign, 150);
        var utmContent = ActivityEventNormalizer.Truncate(ctx?.UtmContent, 150);
        var utmTerm = ActivityEventNormalizer.Truncate(ctx?.UtmTerm, 150);

        var accepted = 0;
        var rejected = 0;
        var dropped = 0;

        if (request.Events is { Count: > 0 })
        {
            foreach (var ev in request.Events)
            {
                if (ev == null)
                {
                    rejected++;
                    continue;
                }

                var eventType = ActivityEventNormalizer.NormalizeWhitelistedEventType(ev.EventType);
                if (eventType == null)
                {
                    rejected++;
                    continue;
                }

                // Stitch guest anonymousId whenever the server has verified an authenticated userId.
                var isIdentityStitch = !string.IsNullOrWhiteSpace(authenticatedUserId)
                    && !string.IsNullOrWhiteSpace(anonymousId);

                var record = new ActivityRecord(
                    EventId: ActivityEventNormalizer.NormalizeEventId(ev.EventId),
                    EventType: eventType,
                    Platform: platform,
                    UserId: authenticatedUserId,
                    AnonymousId: anonymousId,
                    SessionId: sessionId,
                    EntityType: ActivityEventNormalizer.NormalizeEntityType(ev.EntityType),
                    EntityId: ActivityEventNormalizer.Truncate(ev.EntityId, 100),
                    DeviceType: deviceType,
                    Value: ev.Value,
                    Quantity: ev.Quantity,
                    Path: ActivityEventNormalizer.Truncate(ev.Path, 500),
                    UtmSource: utmSource,
                    UtmMedium: utmMedium,
                    UtmCampaign: utmCampaign,
                    UtmContent: utmContent,
                    UtmTerm: utmTerm,
                    Viewport: viewport,
                    Referrer: referrer,
                    IpHash: ipHash,
                    UserAgentFamily: uaFamily,
                    OccurredAtUtc: ActivityEventNormalizer.ClampOccurredAtUtc(ev.OccurredAt, receivedAtUtc),
                    ReceivedAtUtc: receivedAtUtc,
                    MetadataJson: ActivityEventNormalizer.SerializeMetadata(ev.Metadata),
                    Priority: ActivityEventNormalizer.ClassifyPriority(eventType),
                    IsIdentityStitch: isIdentityStitch,
                    IpAddress: ipAddress,
                    IpMasked: ipMasked,
                    Language: language,
                    LandingPath: landingPath,
                    Timezone: timezone);

                if (_ingestionQueue.TryEnqueue(record))
                    accepted++;
                else
                    dropped++;
            }
        }
        else if (request.Activities is { Count: > 0 })
        {
            foreach (var act in request.Activities)
            {
                if (act == null)
                {
                    rejected++;
                    continue;
                }

                var eventType = ActivityEventNormalizer.NormalizeWhitelistedEventType(act.Action);
                if (eventType == null)
                {
                    rejected++;
                    continue;
                }

                var itemAnonymousId = ActivityEventNormalizer.Truncate(act.AnonymousId ?? anonymousId, 100);
                var isIdentityStitch = !string.IsNullOrWhiteSpace(authenticatedUserId)
                    && !string.IsNullOrWhiteSpace(itemAnonymousId);

                var record = new ActivityRecord(
                    EventId: ActivityEventNormalizer.NormalizeEventId(act.EventId),
                    EventType: eventType,
                    Platform: ActivityEventNormalizer.NormalizePlatform(act.Platform ?? request.Platform),
                    UserId: authenticatedUserId,
                    AnonymousId: itemAnonymousId,
                    SessionId: ActivityEventNormalizer.Truncate(act.SessionId ?? sessionId, 150),
                    EntityType: ActivityEventNormalizer.NormalizeEntityType(act.EntityType),
                    EntityId: ActivityEventNormalizer.Truncate(act.EntityId, 100),
                    DeviceType: ActivityEventNormalizer.NormalizeDeviceType(act.DeviceType ?? ctx?.DeviceType, context.UserAgent),
                    Value: act.Value,
                    Quantity: act.Quantity,
                    Path: ActivityEventNormalizer.Truncate(act.Path, 500),
                    UtmSource: ActivityEventNormalizer.Truncate(act.UtmSource ?? utmSource, 100),
                    UtmMedium: ActivityEventNormalizer.Truncate(act.UtmMedium ?? utmMedium, 100),
                    UtmCampaign: ActivityEventNormalizer.Truncate(act.UtmCampaign ?? utmCampaign, 150),
                    UtmContent: utmContent,
                    UtmTerm: utmTerm,
                    Viewport: viewport,
                    Referrer: referrer,
                    IpHash: ipHash,
                    UserAgentFamily: uaFamily,
                    OccurredAtUtc: ActivityEventNormalizer.ClampOccurredAtUtc(act.OccurredAt, receivedAtUtc),
                    ReceivedAtUtc: receivedAtUtc,
                    MetadataJson: ActivityEventNormalizer.SerializeMetadata(null, act.MetadataJson),
                    Priority: ActivityEventNormalizer.ClassifyPriority(eventType),
                    IsIdentityStitch: isIdentityStitch,
                    IpAddress: ActivityEventNormalizer.NormalizeIpAddress(act.IpAddress) ?? ipAddress,
                    IpMasked: ActivityEventNormalizer.MaskIpAddress(act.IpAddress) ?? ipMasked,
                    Language: ActivityEventNormalizer.Truncate(act.Language ?? language, 32),
                    LandingPath: ActivityEventNormalizer.Truncate(act.LandingPath ?? landingPath, 500),
                    Timezone: ActivityEventNormalizer.Truncate(act.Timezone ?? timezone, 64));

                if (_ingestionQueue.TryEnqueue(record))
                    accepted++;
                else
                    dropped++;
            }
        }

        return new ActivityBatchAcceptedResponse
        {
            Accepted = accepted,
            Rejected = rejected,
            Dropped = dropped,
            QueuedAtUtc = receivedAtUtc
        };
    }

    public ActivityIngestionStatsDto GetIngestionStats()
    {
        var depth = _ingestionQueue.ApproximateCount;
        var capacity = _ingestionQueue.Capacity;

        return new ActivityIngestionStatsDto
        {
            Capacity = capacity,
            ApproximateQueueDepth = depth,
            FillRatio = capacity > 0 ? Math.Round((double)depth / capacity, 4) : 0,
            EnqueuedTotal = _ingestionQueue.EnqueuedTotal,
            DroppedTotal = _ingestionQueue.DroppedTotal,
            ShedLowPriorityTotal = _ingestionQueue.ShedLowPriorityTotal,
            FlushedTotal = _ingestionQueue.FlushedTotal
        };
    }

    public async Task<UserActivityDto> TrackActivityAsync(TrackUserActivityDto dto, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        if (string.IsNullOrWhiteSpace(dto.Action))
            throw new ArgumentException("Action is required.", nameof(dto));

        var now = DateTime.UtcNow;
        var normalizedAction = dto.Action.Trim().ToLowerInvariant();
        var occurredAtUtc = ActivityEventNormalizer.ClampOccurredAtUtc(dto.OccurredAt, now);

        var activity = new UserActivity
        {
            EventId = ActivityEventNormalizer.NormalizeEventId(dto.EventId),
            EventType = normalizedAction,
            UserId = ActivityEventNormalizer.Truncate(dto.UserId, 150),
            AnonymousId = ActivityEventNormalizer.Truncate(dto.AnonymousId, 100),
            SessionId = ActivityEventNormalizer.Truncate(dto.SessionId, 150),
            Platform = ActivityEventNormalizer.NormalizePlatform(dto.Platform),
            Action = normalizedAction,
            EntityType = ActivityEventNormalizer.Truncate(dto.EntityType, 100),
            EntityId = ActivityEventNormalizer.Truncate(dto.EntityId, 100),
            DeviceType = ActivityEventNormalizer.NormalizeDeviceType(dto.DeviceType, dto.UserAgent),
            Value = dto.Value,
            Quantity = dto.Quantity,
            Path = ActivityEventNormalizer.Truncate(dto.Path, 500),
            Method = ActivityEventNormalizer.Truncate(dto.Method, 20),
            StatusCode = dto.StatusCode,
            UtmSource = ActivityEventNormalizer.Truncate(dto.UtmSource, 100),
            UtmMedium = ActivityEventNormalizer.Truncate(dto.UtmMedium, 100),
            UtmCampaign = ActivityEventNormalizer.Truncate(dto.UtmCampaign, 150),
            IpAddress = ActivityEventNormalizer.NormalizeIpAddress(dto.IpAddress),
            IpMasked = ActivityEventNormalizer.MaskIpAddress(dto.IpAddress),
            IpHash = ActivityEventNormalizer.ComputeRollingIpHash(dto.IpAddress, now, _ipHashSalt),
            Viewport = ActivityEventNormalizer.Truncate(dto.Viewport, 32),
            Referrer = ActivityEventNormalizer.Truncate(dto.Referrer, 500),
            UserAgentFamily = ActivityEventNormalizer.ParseUserAgentFamily(dto.UserAgent),
            MetadataJson = ActivityEventNormalizer.SerializeMetadata(null, dto.MetadataJson),
            OccurredAtUtc = occurredAtUtc,
            ReceivedAtUtc = now,
            CreatedTime = now
        };

        await _unitOfWork.UserActivities.AddAsync(activity);
        await _unitOfWork.SaveChangesAsync();

        return _mapper.Map<UserActivityDto>(activity);
    }

    public async Task<int> TrackBatchActivitiesAsync(BatchTrackUserActivityDto dto, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);

        if (dto.Activities == null || dto.Activities.Count == 0)
            return 0;

        var now = DateTime.UtcNow;
        var entities = dto.Activities
            .Where(a => !string.IsNullOrWhiteSpace(a.Action))
            .Select(a =>
            {
                var normalizedAction = a.Action.Trim().ToLowerInvariant();
                return new UserActivity
                {
                    EventId = ActivityEventNormalizer.NormalizeEventId(a.EventId),
                    EventType = normalizedAction,
                    UserId = ActivityEventNormalizer.Truncate(a.UserId, 150),
                    AnonymousId = ActivityEventNormalizer.Truncate(a.AnonymousId, 100),
                    SessionId = ActivityEventNormalizer.Truncate(a.SessionId, 150),
                    Platform = ActivityEventNormalizer.NormalizePlatform(a.Platform),
                    Action = normalizedAction,
                    EntityType = ActivityEventNormalizer.Truncate(a.EntityType, 100),
                    EntityId = ActivityEventNormalizer.Truncate(a.EntityId, 100),
                    DeviceType = ActivityEventNormalizer.NormalizeDeviceType(a.DeviceType, a.UserAgent),
                    Value = a.Value,
                    Quantity = a.Quantity,
                    Path = ActivityEventNormalizer.Truncate(a.Path, 500),
                    Method = ActivityEventNormalizer.Truncate(a.Method, 20),
                    StatusCode = a.StatusCode,
                    UtmSource = ActivityEventNormalizer.Truncate(a.UtmSource, 100),
                    UtmMedium = ActivityEventNormalizer.Truncate(a.UtmMedium, 100),
                    UtmCampaign = ActivityEventNormalizer.Truncate(a.UtmCampaign, 150),
                    IpAddress = ActivityEventNormalizer.NormalizeIpAddress(a.IpAddress),
                    IpMasked = ActivityEventNormalizer.MaskIpAddress(a.IpAddress),
                    IpHash = ActivityEventNormalizer.ComputeRollingIpHash(a.IpAddress, now, _ipHashSalt),
                    Viewport = ActivityEventNormalizer.Truncate(a.Viewport, 32),
                    Referrer = ActivityEventNormalizer.Truncate(a.Referrer, 500),
                    UserAgentFamily = ActivityEventNormalizer.ParseUserAgentFamily(a.UserAgent),
                    MetadataJson = ActivityEventNormalizer.SerializeMetadata(null, a.MetadataJson),
                    OccurredAtUtc = ActivityEventNormalizer.ClampOccurredAtUtc(a.OccurredAt, now),
                    ReceivedAtUtc = now,
                    CreatedTime = now
                };
            })
            .ToList();

        if (entities.Count == 0)
            return 0;

        foreach (var entity in entities)
        {
            await _unitOfWork.UserActivities.AddAsync(entity);
        }

        await _unitOfWork.SaveChangesAsync();
        return entities.Count;
    }

    public async Task<PagedResultDto<UserActivityDto>> GetActivitiesAsync(UserActivityFilterDto filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = new UserActivityQuery
        {
            Platform = string.IsNullOrWhiteSpace(filter.Platform) ? null : ActivityEventNormalizer.NormalizePlatform(filter.Platform),
            UserId = filter.UserId,
            AnonymousId = filter.AnonymousId,
            SessionId = filter.SessionId,
            Action = string.IsNullOrWhiteSpace(filter.Action) ? null : filter.Action.Trim().ToLowerInvariant(),
            EventType = string.IsNullOrWhiteSpace(filter.EventType) ? null : filter.EventType.Trim().ToLowerInvariant(),
            EntityType = filter.EntityType,
            EntityId = filter.EntityId,
            DeviceType = string.IsNullOrWhiteSpace(filter.DeviceType) ? null : filter.DeviceType.Trim().ToLowerInvariant(),
            UtmSource = filter.UtmSource,
            UtmCampaign = filter.UtmCampaign,
            IncludeStitchedAnonymous = filter.IncludeStitchedAnonymous,
            FromDate = filter.FromDate,
            ToDate = filter.ToDate,
            Page = filter.Page > 0 ? filter.Page : 1,
            PageSize = filter.PageSize > 0 && filter.PageSize <= 200 ? filter.PageSize : 50
        };

        var totalCount = await _unitOfWork.UserActivities.GetActivitiesCountAsync(query, cancellationToken);
        var items = (await _unitOfWork.UserActivities.GetActivitiesAsync(query, cancellationToken)).ToList();
        var mapped = _mapper.Map<List<UserActivityDto>>(items);

        var anonIds = mapped
            .Where(x => !string.IsNullOrWhiteSpace(x.AnonymousId))
            .Select(x => x.AnonymousId!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var profilesByAnon = new Dictionary<string, VisitorProfile>(StringComparer.Ordinal);
        if (anonIds.Count > 0)
        {
            var profiles = await _unitOfWork.UserActivities.GetVisitorProfilesByAnonymousIdsAsync(anonIds, cancellationToken);
            foreach (var p in profiles)
            {
                profilesByAnon[p.AnonymousId] = p;
            }
        }

        foreach (var dto in mapped)
        {
            if (!string.IsNullOrWhiteSpace(dto.AnonymousId) && profilesByAnon.TryGetValue(dto.AnonymousId, out var profile))
            {
                dto.LastIpAddress = profile.LastIpAddress ?? dto.IpAddress;
                dto.LastIpMasked = profile.LastIpMasked ?? dto.IpMasked;
                dto.Viewport ??= profile.LastViewport;
                dto.FirstReferrer = profile.FirstReferrer;
                dto.FirstLandingPath = profile.FirstLandingPath;
                dto.LastPath = profile.LastPath ?? dto.Path;
                dto.FirstSeenAt = profile.FirstSeenAtUtc;
                dto.IsStitchedFromAnonymous = !string.IsNullOrWhiteSpace(dto.UserId) || !string.IsNullOrWhiteSpace(profile.LinkedUserId);
            }
            else
            {
                dto.LastIpAddress = dto.IpAddress;
                dto.LastIpMasked = dto.IpMasked;
                dto.LastPath = dto.Path;
                dto.IsStitchedFromAnonymous = !string.IsNullOrWhiteSpace(dto.UserId) && !string.IsNullOrWhiteSpace(dto.AnonymousId);
            }
        }

        return new PagedResultDto<UserActivityDto>
        {
            Items = mapped,
            TotalCount = totalCount,
            Page = query.Page,
            PageSize = query.PageSize
        };
    }

    public async Task<UserActivitySummaryDto> GetActivitySummaryAsync(string? platform = null, DateTime? fromDate = null, DateTime? toDate = null, CancellationToken cancellationToken = default)
    {
        var normalizedPlatform = string.IsNullOrWhiteSpace(platform) ? null : ActivityEventNormalizer.NormalizePlatform(platform);

        var allQuery = new UserActivityQuery
        {
            Platform = normalizedPlatform,
            FromDate = fromDate,
            ToDate = toDate,
            Page = 1,
            PageSize = 5000 // Sample size for aggregations
        };

        var activities = (await _unitOfWork.UserActivities.GetActivitiesAsync(allQuery, cancellationToken)).ToList();
        var totalCount = await _unitOfWork.UserActivities.GetActivitiesCountAsync(allQuery, cancellationToken);

        var actionCounts = activities
            .GroupBy(a => string.IsNullOrWhiteSpace(a.EventType) ? a.Action : a.EventType)
            .ToDictionary(g => g.Key, g => g.Count());

        var platformCounts = activities
            .GroupBy(a => a.Platform)
            .ToDictionary(g => g.Key, g => g.Count());

        var topProducts = activities
            .Where(a => (a.EventType == "product_view" || a.Action == "product_view") && !string.IsNullOrWhiteSpace(a.EntityId))
            .GroupBy(a => a.EntityId!)
            .OrderByDescending(g => g.Count())
            .Take(10)
            .Select(g => new TopTrackedEntityDto
            {
                EntityId = g.Key,
                Count = g.Count()
            })
            .ToList();

        var topSearches = activities
            .Where(a => (a.EventType is "search" or "search_performed" || a.Action is "search" or "search_performed") && !string.IsNullOrWhiteSpace(a.EntityId))
            .GroupBy(a => a.EntityId!)
            .OrderByDescending(g => g.Count())
            .Take(10)
            .Select(g => new TopTrackedEntityDto
            {
                EntityId = g.Key,
                Count = g.Count()
            })
            .ToList();

        return new UserActivitySummaryDto
        {
            TotalEvents = totalCount,
            UniqueUsers = activities.Where(a => !string.IsNullOrWhiteSpace(a.UserId)).Select(a => a.UserId!).Distinct().Count(),
            UniqueSessions = activities.Where(a => !string.IsNullOrWhiteSpace(a.SessionId)).Select(a => a.SessionId!).Distinct().Count(),
            ActionBreakdown = actionCounts,
            PlatformBreakdown = platformCounts,
            TopViewedProducts = topProducts,
            TopSearchedKeywords = topSearches
        };
    }

    public async Task<IReadOnlyList<DailyFunnelMetricDto>> GetDailyFunnelMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        var end = (toDate ?? DateTime.UtcNow).Date;
        var start = (fromDate ?? end.AddDays(-29)).Date;
        var rows = await _unitOfWork.UserActivities.GetDailyFunnelMetricsAsync(start, end, cancellationToken);
        return _mapper.Map<IReadOnlyList<DailyFunnelMetricDto>>(rows);
    }

    public async Task<IReadOnlyList<DailyProductMetricDto>> GetDailyProductMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var end = (toDate ?? DateTime.UtcNow).Date;
        var start = (fromDate ?? end.AddDays(-29)).Date;
        var rows = await _unitOfWork.UserActivities.GetDailyProductMetricsAsync(start, end, Math.Clamp(top, 1, 200), cancellationToken);
        return _mapper.Map<IReadOnlyList<DailyProductMetricDto>>(rows);
    }

    public async Task<IReadOnlyList<DailyCampaignMetricDto>> GetDailyCampaignMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        var end = (toDate ?? DateTime.UtcNow).Date;
        var start = (fromDate ?? end.AddDays(-29)).Date;
        var rows = await _unitOfWork.UserActivities.GetDailyCampaignMetricsAsync(start, end, cancellationToken);
        return _mapper.Map<IReadOnlyList<DailyCampaignMetricDto>>(rows);
    }

    public async Task<IReadOnlyList<DailySearchMetricDto>> GetDailySearchMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var end = (toDate ?? DateTime.UtcNow).Date;
        var start = (fromDate ?? end.AddDays(-29)).Date;
        var rows = await _unitOfWork.UserActivities.GetDailySearchMetricsAsync(start, end, Math.Clamp(top, 1, 200), cancellationToken);
        return _mapper.Map<IReadOnlyList<DailySearchMetricDto>>(rows);
    }

    public async Task<IReadOnlyList<DailyBannerMetricDto>> GetDailyBannerMetricsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int top = 50,
        CancellationToken cancellationToken = default)
    {
        var end = (toDate ?? DateTime.UtcNow).Date;
        var start = (fromDate ?? end.AddDays(-29)).Date;
        var rows = await _unitOfWork.UserActivities.GetDailyBannerMetricsAsync(start, end, Math.Clamp(top, 1, 200), cancellationToken);
        return _mapper.Map<IReadOnlyList<DailyBannerMetricDto>>(rows);
    }

    public async Task<IReadOnlyList<DailyWebVitalDto>> GetDailyWebVitalsAsync(
        DateTime? fromDate = null,
        DateTime? toDate = null,
        CancellationToken cancellationToken = default)
    {
        var end = (toDate ?? DateTime.UtcNow).Date;
        var start = (fromDate ?? end.AddDays(-29)).Date;
        var rows = await _unitOfWork.UserActivities.GetDailyWebVitalsAsync(start, end, cancellationToken);
        return _mapper.Map<IReadOnlyList<DailyWebVitalDto>>(rows);
    }
}
