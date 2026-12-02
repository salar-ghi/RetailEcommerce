using System.Security.Claims;
using Application.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize(Roles = "Admin,Manager,Analytics,Developer")]
public class ActivityController : ControllerBase
{
    public const int MaxBatchBodyBytes = 65_536;
    public const int MaxSingleTrackBodyBytes = 16_384;

    private readonly IUserActivityService _activityService;
    private readonly IActivityAnalyticsReadService _analyticsReadService;
    private readonly IActivityRollupService _rollupService;
    private readonly IBehaviorGoalService _goalService;

    public ActivityController(
        IUserActivityService activityService,
        IActivityAnalyticsReadService analyticsReadService,
        IActivityRollupService rollupService,
        IBehaviorGoalService? goalService = null)
    {
        _activityService = activityService;
        _analyticsReadService = analyticsReadService;
        _rollupService = rollupService;
        _goalService = goalService!;
    }

    // ==================== CQRS WRITE PATH (NON-BLOCKING < 1ms, PUBLIC STOREFRONT) ====================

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

    // ==================== CQRS READ PATH (SUMMARY TABLES + 5-15m CACHE, < 20ms) ====================

    /// <summary>
    /// Unified cached analytics dashboard payload for store-panel.
    /// Reads exclusively from pre-aggregated summary tables (zero GROUP BY on raw UserActivities).
    /// </summary>
    [HttpGet("analytics/dashboard")]
    public async Task<ActionResult<ActivityAnalyticsDashboardDto>> GetAnalyticsDashboard(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int top = 20,
        CancellationToken cancellationToken = default)
    {
        var dashboard = await _analyticsReadService.GetDashboardAsync(fromDate, toDate, top, cancellationToken);
        return Ok(dashboard);
    }

    [HttpGet("analytics/funnel")]
    [HttpGet("rollups/funnel")]
    public async Task<ActionResult<IReadOnlyList<DailyFunnelMetricDto>>> GetFunnelMetrics(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken = default)
    {
        var rows = await _analyticsReadService.GetFunnelMetricsAsync(fromDate, toDate, cancellationToken);
        return Ok(rows);
    }

    [HttpGet("analytics/checkout-friction")]
    [HttpGet("rollups/checkout-friction")]
    public async Task<ActionResult<CheckoutFrictionReportDto>> GetCheckoutFriction(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] string? deviceType = null,
        CancellationToken cancellationToken = default)
    {
        var report = await _analyticsReadService.GetCheckoutFrictionAsync(fromDate, toDate, deviceType, cancellationToken);
        return Ok(report);
    }

    [HttpGet("analytics/products")]
    [HttpGet("rollups/products")]
    public async Task<ActionResult<IReadOnlyList<DailyProductMetricDto>>> GetDailyProductMetrics(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int top = 50,
        CancellationToken cancellationToken = default)
    {
        var rows = await _analyticsReadService.GetProductMetricsAsync(fromDate, toDate, top, cancellationToken);
        return Ok(rows);
    }

    [HttpGet("analytics/products/intro-comparison")]
    public async Task<ActionResult<IntroComparisonDto>> GetProductIntroComparison(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken = default)
    {
        var comparison = await _analyticsReadService.GetIntroComparisonAsync(fromDate, toDate, cancellationToken);
        return Ok(comparison);
    }

    [HttpGet("analytics/search")]
    [HttpGet("rollups/search-terms")]
    public async Task<ActionResult<IReadOnlyList<DailySearchMetricDto>>> GetDailySearchMetrics(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int top = 50,
        [FromQuery] bool zeroResultsOnly = false,
        CancellationToken cancellationToken = default)
    {
        var rows = await _analyticsReadService.GetSearchMetricsAsync(fromDate, toDate, top, zeroResultsOnly, cancellationToken);
        return Ok(rows);
    }

    [HttpGet("analytics/filter-gaps")]
    [HttpGet("rollups/filter-gaps")]
    public async Task<ActionResult<IReadOnlyList<DailyFilterGapMetricDto>>> GetFilterGaps(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int top = 50,
        [FromQuery] bool zeroResultsOnly = true,
        CancellationToken cancellationToken = default)
    {
        var rows = await _analyticsReadService.GetFilterGapsAsync(fromDate, toDate, top, zeroResultsOnly, cancellationToken);
        return Ok(rows);
    }

    [HttpGet("analytics/pricing-promo")]
    [HttpGet("rollups/pricing-promo")]
    public async Task<ActionResult<PricingPromoAnalyticsDto>> GetPricingPromo(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int top = 50,
        CancellationToken cancellationToken = default)
    {
        var report = await _analyticsReadService.GetPricingPromoAsync(fromDate, toDate, top, cancellationToken);
        return Ok(report);
    }

    [HttpGet("analytics/banners")]
    [HttpGet("rollups/banners")]
    public async Task<ActionResult<IReadOnlyList<DailyBannerMetricDto>>> GetDailyBannerMetrics(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int top = 50,
        CancellationToken cancellationToken = default)
    {
        var rows = await _analyticsReadService.GetBannerMetricsAsync(fromDate, toDate, top, cancellationToken);
        return Ok(rows);
    }

    [HttpGet("analytics/web-vitals")]
    [HttpGet("rollups/web-vitals")]
    public async Task<ActionResult<IReadOnlyList<DailyWebVitalDto>>> GetDailyWebVitals(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken = default)
    {
        var rows = await _analyticsReadService.GetWebVitalsAsync(fromDate, toDate, cancellationToken);
        return Ok(rows);
    }

    [HttpGet("analytics/campaigns")]
    [HttpGet("rollups/campaigns")]
    public async Task<ActionResult<IReadOnlyList<DailyCampaignMetricDto>>> GetDailyCampaignMetrics(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        CancellationToken cancellationToken = default)
    {
        var rows = await _analyticsReadService.GetCampaignMetricsAsync(fromDate, toDate, cancellationToken);
        return Ok(rows);
    }

    /// <summary>
    /// Server-paginated per-user behavior summary joined with Users and stitched anonymous history.
    /// Segments: all | high_intent | cart_abandoner | friction_hit | zero_search.
    /// </summary>
    [HttpGet("analytics/users")]
    public async Task<ActionResult<PagedResultDto<UserBehaviorSummaryDto>>> GetUsersBehaviorSummary(
        [FromQuery] DateTime? fromDate,
        [FromQuery] DateTime? toDate,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? segment = null,
        [FromQuery] string? search = null,
        [FromQuery] string? deviceType = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _analyticsReadService.GetUsersSummaryAsync(
            fromDate, toDate, page, pageSize, segment, search, deviceType, cancellationToken);
        return Ok(result);
    }

    // ==================== KPI GOALS (SERVER-PERSISTED FOR STORE-PANEL) ====================

    [HttpGet("goals")]
    public async Task<ActionResult<IReadOnlyList<BehaviorGoalDto>>> GetGoals(
        [FromQuery] string? userId = null,
        [FromQuery] bool includeAll = false,
        CancellationToken cancellationToken = default)
    {
        var goals = await _goalService.GetGoalsAsync(userId, includeAll, cancellationToken);
        return Ok(goals);
    }

    [HttpPost("goals")]
    public async Task<ActionResult<BehaviorGoalDto>> CreateGoal(
        [FromBody] CreateBehaviorGoalRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.MetricKey))
            return BadRequest("Title and MetricKey are required.");

        var created = await _goalService.CreateGoalAsync(request, ResolveAuthenticatedUserId(), cancellationToken);
        return Ok(created);
    }

    [HttpDelete("goals/{id}")]
    public async Task<IActionResult> DeleteGoal(string id, CancellationToken cancellationToken = default)
    {
        var deleted = await _goalService.DeleteGoalAsync(id, cancellationToken);
        return deleted ? NoContent() : NotFound();
    }

    // ==================== RAW EXPLORER & ADMIN OPERATIONS ====================

    /// <summary>
    /// Query individual tracked activities with filtering by platform, user (with stitched anonymous history),
    /// anonymousId, session, eventType/action, entity, UTM campaign, and date range.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<PagedResultDto<UserActivityDto>>> GetActivities([FromQuery] UserActivityFilterDto filter, CancellationToken cancellationToken)
    {
        var result = await _activityService.GetActivitiesAsync(filter, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Legacy summary endpoint kept for backward compatibility (prefer GET /api/Activity/analytics/dashboard).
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
    /// On-demand trigger to recompute all summary tables for a given UTC date (defaults to today UTC)
    /// and immediately invalidate cached dashboard responses.
    /// </summary>
    [HttpPost("rollups/run")]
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
