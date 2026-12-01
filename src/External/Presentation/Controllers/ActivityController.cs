using System.Security.Claims;
using Application.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class ActivityController : ControllerBase
{
    public const int MaxBatchBodyBytes = 65_536;
    public const int MaxSingleTrackBodyBytes = 16_384;

    private readonly IUserActivityService _activityService;
    private readonly IActivityRollupService _rollupService;

    public ActivityController(
        IUserActivityService activityService,
        IActivityRollupService rollupService)
    {
        _activityService = activityService;
        _rollupService = rollupService;
    }

    /// <summary>
    /// Non-blocking batch ingestion endpoint (&lt; 1ms) matching bazaar-azad/src/lib/activity/transport.ts.
    /// Allows anonymous guests via anonymousId while overriding userId strictly from the verified JWT claim
    /// whenever authenticated (never trusts client-sent userId when unauthenticated).
    /// Enqueues validated events into the bounded Channel&lt;ActivityRecord&gt; and immediately returns 202 Accepted.
    /// </summary>
    [HttpPost("batch")]
    [AllowAnonymous]
    [EnableRateLimiting("ActivityBatchPolicy")]
    [RequestSizeLimit(MaxBatchBodyBytes)]
    [ProducesResponseType(typeof(ActivityBatchAcceptedResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public ActionResult<ActivityBatchAcceptedResponse> TrackBatch([FromBody] ActivityBatchRequest? request)
    {
        if (request == null)
            return BadRequest("Request payload is required.");

        var eventCount = request.Events?.Count ?? request.Activities?.Count ?? 0;
        if (eventCount == 0 || eventCount > ActivityEventNormalizer.MaxBatchEvents)
        {
            return BadRequest($"Batch must contain between 1 and {ActivityEventNormalizer.MaxBatchEvents} events.");
        }

        var context = new ActivityRequestContext(
            AuthenticatedUserId: ResolveAuthenticatedUserId(),
            RemoteIpAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent: HttpContext.Request.Headers.UserAgent.ToString(),
            ReceivedAtUtc: DateTime.UtcNow);

        var accepted = _activityService.EnqueueBatch(request, context);
        return Accepted(accepted);
    }

    /// <summary>
    /// Record a single user action or interaction (legacy compatibility endpoint).
    /// Overrides UserId from verified JWT claim when authenticated and clears untrusted client UserId for guests.
    /// </summary>
    [HttpPost("track")]
    [AllowAnonymous]
    [RequestSizeLimit(MaxSingleTrackBodyBytes)]
    public async Task<ActionResult<UserActivityDto>> Track([FromBody] TrackUserActivityDto dto, CancellationToken cancellationToken)
    {
        if (dto == null || string.IsNullOrWhiteSpace(dto.Action))
            return BadRequest("Action is required.");

        dto.UserId = ResolveAuthenticatedUserId();
        dto.IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
        dto.UserAgent ??= HttpContext.Request.Headers.UserAgent.ToString();
        dto.Path ??= HttpContext.Request.Path;

        var result = await _activityService.TrackActivityAsync(dto, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Query tracked activities with filtering by platform, user (with stitched anonymous history),
    /// anonymousId, session, eventType/action, entity, UTM campaign, and date range.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResultDto<UserActivityDto>>> GetActivities([FromQuery] UserActivityFilterDto filter, CancellationToken cancellationToken)
    {
        var result = await _activityService.GetActivitiesAsync(filter, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Retrieve activity summary and behavioral aggregations (top viewed products, search keywords, action breakdown).
    /// </summary>
    [HttpGet("summary")]
    public async Task<ActionResult<UserActivitySummaryDto>> GetSummary(
        [FromQuery] string? platform,
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken)
    {
        var result = await _activityService.GetActivitySummaryAsync(platform, fromDate, toDate, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Fast pre-aggregated daily product funnel metrics (impressions, clicks, views, cart adds, purchases, revenue).
    /// </summary>
    [HttpGet("rollups/products")]
    public async Task<ActionResult<IReadOnlyList<DailyProductMetricDto>>> GetDailyProductMetrics(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int top = 50,
        CancellationToken cancellationToken = default)
    {
        var rows = await _activityService.GetDailyProductMetricsAsync(fromDate, toDate, top, cancellationToken);
        return Ok(rows);
    }

    /// <summary>
    /// Fast pre-aggregated daily UTM campaign &amp; device attribution metrics.
    /// </summary>
    [HttpGet("rollups/campaigns")]
    public async Task<ActionResult<IReadOnlyList<DailyCampaignMetricDto>>> GetDailyCampaignMetrics(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken = default)
    {
        var rows = await _activityService.GetDailyCampaignMetricsAsync(fromDate, toDate, cancellationToken);
        return Ok(rows);
    }

    /// <summary>
    /// Fast pre-aggregated daily search term demand and zero-result search metrics.
    /// </summary>
    [HttpGet("rollups/search-terms")]
    public async Task<ActionResult<IReadOnlyList<DailySearchTermDto>>> GetDailySearchTerms(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int top = 50,
        CancellationToken cancellationToken = default)
    {
        var rows = await _activityService.GetDailySearchTermsAsync(fromDate, toDate, top, cancellationToken);
        return Ok(rows);
    }

    /// <summary>
    /// On-demand trigger to recompute daily rollup tables for a given UTC date (defaults to today UTC).
    /// </summary>
    [HttpPost("rollups/run")]
    [Authorize(Roles = "Admin,Manager,Analytics,Developer")]
    public async Task<ActionResult<ActivityRollupRunResultDto>> RunDailyRollup(
        [FromQuery] DateTime? date,
        CancellationToken cancellationToken = default)
    {
        var targetDate = (date ?? DateTime.UtcNow).Date;
        var result = await _rollupService.AggregateDateAsync(targetDate, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Live ingestion queue health metrics (depth, fill ratio, enqueued/shed/flushed totals).
    /// </summary>
    [HttpGet("ingestion/stats")]
    [Authorize(Roles = "Admin,Manager,Analytics,Developer")]
    public ActionResult<ActivityIngestionStatsDto> GetIngestionStats()
    {
        return Ok(_activityService.GetIngestionStats());
    }

    private string? ResolveAuthenticatedUserId()
    {
        if (User?.Identity?.IsAuthenticated != true)
            return null;

        return User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");
    }
}
