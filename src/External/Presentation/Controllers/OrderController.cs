using Microsoft.AspNetCore.Mvc;

namespace Presentation.Controllers;

[ApiController]
[Route("api/[controller]")]
public class OrderController : ControllerBase
{
    private readonly IOrderService _orderService;
    private readonly IHomeCacheService _homeCacheService;

    public OrderController(
        IOrderService orderService,
        IHomeCacheService homeCacheService)
    {
        _orderService = orderService;
        _homeCacheService = homeCacheService;
    }

    [HttpGet("admin/orders")]
    public async Task<ActionResult<IEnumerable<OrderDto>>> ListOrders()
    {
        var orders = await _orderService.ListOrdersAsync();
        return Ok(orders);
    }

    [HttpPost("admin/orders")]
    public async Task<ActionResult<OrderDto>> CreateManualOrder([FromBody] CreateManualOrderRequest request)
    {
        var order = await _orderService.CreateManualOrderAsync(request);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetOrderById), new { orderId = order.Id }, order);
    }


    [HttpPut("admin/orders/{orderId}")]
    public async Task<ActionResult<OrderDto>> UpdateManualOrder(string orderId, [FromBody] UpdateManualOrderRequest request)
    {
        var order = await _orderService.UpdateManualOrderAsync(orderId, request);
        return Ok(order);
    }

    [HttpPost("admin/orders/{orderId}/returns")]
    public async Task<IActionResult> CreateReturn(string orderId, [FromBody] CreateReturnRequest request)
    {
        request.OrderId = orderId;
        await _orderService.CreateReturnAsync(request);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpGet("admin/returns")]
    public async Task<ActionResult<IEnumerable<OrderDto>>> ListReturns()
    {
        var returns = await _orderService.ListReturnsAsync();
        return Ok(returns);
    }

    [HttpGet("admin/orders/{orderId}")]
    public async Task<ActionResult<OrderDto>> GetOrderById(string orderId)
    {
        var order = await _orderService.GetOrderByIdAsync(orderId);
        return Ok(order);
    }

    // The storefront posts the checkout payload directly to /api/Order/orders.
    // Admin-created orders use /api/Order/admin/orders and the separate manual contract.
    [HttpPost("orders")]
    public async Task<ActionResult<StorefrontOrderResponseDto>> CreateOrder([FromBody] CreateStorefrontOrderRequest request, CancellationToken cancellationToken)
    {
        var checkout = await _orderService.CreateStorefrontOrderCheckoutAsync(request, cancellationToken);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetOrder), new { userId = request.UserId, orderId = checkout.Order.Id }, checkout);
    }

    [HttpGet("orders/{orderId}")]
    public async Task<ActionResult<OrderDto>> GetStorefrontOrderById(string orderId)
    {
        var order = await _orderService.GetOrderByIdAsync(orderId);
        return Ok(order);
    }

    [HttpGet("{userId}/{orderId}")]
    public async Task<ActionResult<OrderDto>> GetOrder(string userId, string orderId)
    {
        var order = await _orderService.GetOrderAsync(userId, orderId);
        return Ok(order);
    }

    [HttpGet("{userId}")]
    public async Task<ActionResult<IEnumerable<OrderDto>>> GetUserOrders(string userId)
    {
        var orders = await _orderService.GetUserOrdersAsync(userId);
        return Ok(orders);
    }

    [HttpPut("{orderId}/status")]
    public async Task<IActionResult> UpdateOrderStatus(string orderId, [FromBody] UpdateOrderStatusRequest request)
    {
        await _orderService.UpdateOrderStatusAsync(orderId, request.Status);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("{orderId}")]
    public async Task<IActionResult> CancelOrder(string orderId)
    {
        await _orderService.CancelOrderAsync(orderId);
        _homeCacheService.Invalidate();
        return NoContent();
    }
}
