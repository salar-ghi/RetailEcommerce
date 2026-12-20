namespace Application.Interfaces;

public interface IPaymentService
{
    Task<PaymentDto> CreatePaymentAsync(PaymentDto paymentDto);
    Task<PaymentDto> GetPaymentByIdAsync(string id);
    Task<IEnumerable<PaymentDto>> GetPaymentsByOrderIdAsync(string orderId);
    Task<GatewaySessionDto> InitiateExistingPaymentAsync(
        string orderId,
        string paymentId,
        string? providerKey = null,
        string? customerEmail = null,
        string? customerMobile = null,
        CancellationToken cancellationToken = default);
    Task<GatewayCallbackResultDto> HandleGatewayCallbackAsync(
        string providerKey,
        string? authority,
        string? status,
        CancellationToken cancellationToken = default);
    Task<RetryPaymentResponseDto> RetryOrderPaymentAsync(
        string orderId,
        string currentUserId,
        string? providerKey = null,
        CancellationToken cancellationToken = default);
    Task<OrderPaymentStatusDto> GetOrderPaymentStatusAsync(
        string orderId,
        string currentUserId,
        CancellationToken cancellationToken = default);
}
