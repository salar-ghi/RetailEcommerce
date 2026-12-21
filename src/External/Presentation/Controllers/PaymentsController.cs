using Microsoft.AspNetCore.Authorization;
using Presentation.Helpers;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class PaymentsController : ControllerBase
{
    private readonly IPaymentService _paymentService;
    private readonly IOrderService _orderService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IUserService _userService;

    public PaymentsController(
        IPaymentService paymentService,
        IOrderService orderService,
        ICurrentUserService currentUserService,
        IUserService userService)
    {
        _paymentService = paymentService;
        _orderService = orderService;
        _currentUserService = currentUserService;
        _userService = userService;
    }

    [HttpPost]
    [RequirePermission(PermissionCatalog.OrdersWrite, PermissionCatalog.FinanceTransactionsWrite)]
    public async Task<IActionResult> CreatePayment([FromBody] PaymentDto paymentDto)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        var rawMethod = (paymentDto.PaymentMethod ?? paymentDto.Method ?? string.Empty).Trim().Replace("-", "_").ToLowerInvariant();
        if (rawMethod is "online_gateway" or "onlinegateway" or "online" or "zarinpal" or "idpay" or "saman" or "mellat")
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = "Online gateway payments cannot be created or finalized manually; they must be verified through the gateway callback.",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }

        var result = await _paymentService.CreatePaymentAsync(paymentDto);
        return CreatedAtAction(nameof(GetPaymentById), new { id = result.Id }, result);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetPaymentById(string id)
    {
        var payment = await _paymentService.GetPaymentByIdAsync(id);
        if (payment == null) return NotFound();

        if (!string.IsNullOrWhiteSpace(payment.OrderId))
        {
            var order = await _orderService.GetOrderByIdAsync(payment.OrderId);
            if (!string.Equals(order.CustomerId, _currentUserService.UserId, StringComparison.Ordinal))
            {
                var denied = await PermissionAuthorizationHelper.RequireAnyPermissionAsync(
                    this, _userService, _currentUserService,
                    PermissionCatalog.OrdersRead, PermissionCatalog.FinanceTransactionsRead);
                if (denied != null) return denied;
            }
        }
        else
        {
            var denied = await PermissionAuthorizationHelper.RequireAnyPermissionAsync(
                this, _userService, _currentUserService,
                PermissionCatalog.OrdersRead, PermissionCatalog.FinanceTransactionsRead);
            if (denied != null) return denied;
        }

        return Ok(payment);
    }

    [HttpGet("order/{orderId}")]
    public async Task<IActionResult> GetPaymentsByOrderId(string orderId)
    {
        var order = await _orderService.GetOrderByIdAsync(orderId);
        if (!string.Equals(order.CustomerId, _currentUserService.UserId, StringComparison.Ordinal))
        {
            var denied = await PermissionAuthorizationHelper.RequireAnyPermissionAsync(
                this, _userService, _currentUserService,
                PermissionCatalog.OrdersRead, PermissionCatalog.FinanceTransactionsRead);
            if (denied != null) return denied;
        }

        var payments = await _paymentService.GetPaymentsByOrderIdAsync(orderId);
        return Ok(payments);
    }

    [AllowAnonymous]
    [HttpGet("callback/{provider}")]
    public async Task<IActionResult> Callback(
        string provider,
        [FromQuery(Name = "Authority")] string? authority,
        [FromQuery(Name = "Status")] string? status,
        CancellationToken cancellationToken)
    {
        var result = await _paymentService.HandleGatewayCallbackAsync(provider, authority, status, cancellationToken);
        return Redirect(result.RedirectUrl);
    }

    [Authorize]
    [HttpPost("orders/{orderId}/retry")]
    public async Task<IActionResult> RetryOrderPayment(
        string orderId,
        [FromBody] RetryPaymentRequestDto? request,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _paymentService.RetryOrderPaymentAsync(
                orderId,
                _currentUserService.UserId,
                request?.Provider,
                cancellationToken);
            return Ok(result);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [Authorize]
    [HttpGet("orders/{orderId}/status")]
    public async Task<IActionResult> GetOrderPaymentStatus(
        string orderId,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _paymentService.GetOrderPaymentStatusAsync(
                orderId,
                _currentUserService.UserId,
                cancellationToken);
            return Ok(result);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }
}
