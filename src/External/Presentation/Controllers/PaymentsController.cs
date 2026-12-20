using Microsoft.AspNetCore.Authorization;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class PaymentsController : ControllerBase
{
    private readonly IPaymentService _paymentService;
    private readonly ICurrentUserService _currentUserService;

    public PaymentsController(IPaymentService paymentService, ICurrentUserService currentUserService)
    {
        _paymentService = paymentService;
        _currentUserService = currentUserService;
    }

    [HttpPost]
    public async Task<IActionResult> CreatePayment([FromBody] PaymentDto paymentDto)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        var result = await _paymentService.CreatePaymentAsync(paymentDto);
        return CreatedAtAction(nameof(GetPaymentById), new { id = result.Id }, result);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetPaymentById(string id)
    {
        var payment = await _paymentService.GetPaymentByIdAsync(id);
        if (payment == null) return NotFound();
        return Ok(payment);
    }

    [HttpGet("order/{orderId}")]
    public async Task<IActionResult> GetPaymentsByOrderId(string orderId)
    {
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