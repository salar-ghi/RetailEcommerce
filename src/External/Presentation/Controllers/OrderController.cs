using Application.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Presentation.Helpers;

namespace Presentation.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class OrderController : ControllerBase
{
    private const string CreateManualOrderIdempotencyScope = "order:admin:create";

    private readonly IOrderService _orderService;
    private readonly IHomeCacheService _homeCacheService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IUserService _userService;

    public OrderController(
        IOrderService orderService,
        IHomeCacheService homeCacheService,
        ICurrentUserService currentUserService,
        IUserService userService)
    {
        _orderService = orderService;
        _homeCacheService = homeCacheService;
        _currentUserService = currentUserService;
        _userService = userService;
    }

    [HttpGet("admin/orders")]
    [RequirePermission(PermissionCatalog.OrdersRead)]
    public async Task<ActionResult<OrderPagedResultDto>> ListOrders(
        [FromQuery] OrderQueryParams? query = null,
        CancellationToken cancellationToken = default)
    {
        var orders = await _orderService.ListOrdersPagedAsync(query ?? new OrderQueryParams(), cancellationToken);
        return Ok(orders);
    }

    [HttpGet("admin/orders/analytics")]
    [RequirePermission(PermissionCatalog.OrdersRead)]
    public async Task<ActionResult<OrderAnalyticsDto>> GetOrderAnalytics(
        [FromQuery] OrderAnalyticsQueryParams? query = null,
        CancellationToken cancellationToken = default)
    {
        var analytics = await _orderService.GetOrderAnalyticsAsync(query ?? new OrderAnalyticsQueryParams(), cancellationToken);
        return Ok(analytics);
    }

    [HttpGet("admin/customers/segments")]
    [RequirePermission(PermissionCatalog.OrdersRead)]
    public async Task<ActionResult<CustomerSegmentsResponseDto>> GetCustomerSegments(
        [FromQuery] CustomerSegmentsQueryParams? query = null,
        CancellationToken cancellationToken = default)
    {
        var segments = await _orderService.GetCustomerSegmentsAsync(query ?? new CustomerSegmentsQueryParams(), cancellationToken);
        return Ok(segments);
    }

    [HttpPost("admin/orders")]
    [RequirePermission(PermissionCatalog.OrdersWrite)]
    public async Task<ActionResult<OrderDto>> CreateManualOrder(
        [FromBody] CreateManualOrderRequest request,
        [FromServices] IMemoryCache memoryCache,
        [FromServices] IRedisCacheService? redisCache = null,
        CancellationToken cancellationToken = default)
    {
        var idempotencyKey = Request?.Headers["Idempotency-Key"].FirstOrDefault()?.Trim();
        var userId = _currentUserService.UserId
                     ?? User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? User?.FindFirst("sub")?.Value;

        var order = await IdempotencyHelper.ExecuteAsync(
            CreateManualOrderIdempotencyScope,
            userId,
            idempotencyKey,
            async () =>
            {
                var created = await _orderService.CreateManualOrderAsync(request);
                await InvalidateHomeCacheAsync();
                return created;
            },
            memoryCache,
            redisCache,
            cancellationToken: cancellationToken);

        return CreatedAtAction(nameof(GetOrderById), new { orderId = order.Id }, order);
    }

    [HttpPut("admin/orders/{orderId}")]
    [RequirePermission(PermissionCatalog.OrdersUpdate, PermissionCatalog.OrdersWrite)]
    public async Task<ActionResult<OrderDto>> UpdateManualOrder(string orderId, [FromBody] UpdateManualOrderRequest request)
    {
        var order = await _orderService.UpdateManualOrderAsync(orderId, request);
        return Ok(order);
    }

    [HttpPost("admin/orders/{orderId}/returns")]
    [RequirePermission(PermissionCatalog.OrdersReturnsWrite)]
    public async Task<IActionResult> CreateReturn(string orderId, [FromBody] CreateReturnRequest request)
    {
        request.OrderId = orderId;
        await _orderService.CreateReturnAsync(request);
        await InvalidateHomeCacheAsync();
        return NoContent();
    }

    [HttpGet("admin/returns")]
    [RequirePermission(PermissionCatalog.OrdersReturnsRead, PermissionCatalog.OrdersRead)]
    public async Task<ActionResult<IEnumerable<OrderDto>>> ListReturns()
    {
        var returns = await _orderService.ListReturnsAsync();
        return Ok(returns);
    }

    [HttpGet("admin/orders/{orderId}")]
    [RequirePermission(PermissionCatalog.OrdersRead)]
    public async Task<ActionResult<OrderDto>> GetOrderById(string orderId)
    {
        var order = await _orderService.GetOrderByIdAsync(orderId);
        return Ok(order);
    }

    // Storefront checkout always binds the order owner to the authenticated token identity.
    [HttpPost("orders")]
    public async Task<ActionResult<StorefrontOrderResponseDto>> CreateOrder([FromBody] CreateStorefrontOrderRequest request, CancellationToken cancellationToken)
    {
        var actorId = _currentUserService.UserId;
        if (string.IsNullOrWhiteSpace(actorId))
        {
            return Unauthorized();
        }

        request.UserId = actorId;
        var checkout = await _orderService.CreateStorefrontOrderCheckoutAsync(request, cancellationToken);
        await InvalidateHomeCacheAsync();
        return CreatedAtAction(nameof(GetOrder), new { userId = actorId, orderId = checkout.Order.Id }, checkout);
    }

    [HttpGet("orders/{orderId}")]
    public async Task<ActionResult<OrderDto>> GetStorefrontOrderById(string orderId)
    {
        var order = await _orderService.GetOrderByIdAsync(orderId);
        if (!string.Equals(order.CustomerId, _currentUserService.UserId, StringComparison.Ordinal))
        {
            var denied = await PermissionAuthorizationHelper.RequirePermissionAsync(
                this, _userService, _currentUserService, PermissionCatalog.OrdersRead);
            if (denied != null)
            {
                return (ActionResult)denied;
            }
        }

        return Ok(order);
    }

    [HttpGet("{userId}/{orderId}")]
    public async Task<ActionResult<OrderDto>> GetOrder(string userId, string orderId)
    {
        var targetUserId = userId;
        if (!string.Equals(userId, _currentUserService.UserId, StringComparison.Ordinal))
        {
            var denied = await PermissionAuthorizationHelper.RequirePermissionAsync(
                this, _userService, _currentUserService, PermissionCatalog.OrdersRead);
            if (denied != null)
            {
                return (ActionResult)denied;
            }
        }

        var order = await _orderService.GetOrderAsync(targetUserId, orderId);
        return Ok(order);
    }

    [HttpGet("{userId}")]
    public async Task<ActionResult<IEnumerable<OrderDto>>> GetUserOrders(string userId)
    {
        if (!string.Equals(userId, _currentUserService.UserId, StringComparison.Ordinal))
        {
            var denied = await PermissionAuthorizationHelper.RequirePermissionAsync(
                this, _userService, _currentUserService, PermissionCatalog.OrdersRead);
            if (denied != null)
            {
                return (ActionResult)denied;
            }
        }

        var orders = await _orderService.GetUserOrdersAsync(userId);
        return Ok(orders);
    }

    [HttpPut("{orderId}/status")]
    [RequirePermission(PermissionCatalog.OrdersUpdate, PermissionCatalog.OrdersWrite)]
    public async Task<IActionResult> UpdateOrderStatus(string orderId, [FromBody] UpdateOrderStatusRequest request)
    {
        await _orderService.UpdateOrderStatusAsync(orderId, request.Status);
        await InvalidateHomeCacheAsync();
        return NoContent();
    }

    [HttpDelete("{orderId}")]
    public async Task<IActionResult> CancelOrder(string orderId)
    {
        var order = await _orderService.GetOrderByIdAsync(orderId);
        if (!string.Equals(order.CustomerId, _currentUserService.UserId, StringComparison.Ordinal))
        {
            var denied = await PermissionAuthorizationHelper.RequireAnyPermissionAsync(
                this, _userService, _currentUserService, PermissionCatalog.OrdersDelete, PermissionCatalog.OrdersUpdate);
            if (denied != null)
            {
                return denied;
            }
        }

        await _orderService.CancelOrderAsync(orderId);
        await InvalidateHomeCacheAsync();
        return NoContent();
    }

    private async Task InvalidateHomeCacheAsync()
    {
        _homeCacheService.Invalidate();
        await _homeCacheService.ClearDistributedAsync();
    }
}
