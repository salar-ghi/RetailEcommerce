namespace Application.Interfaces;

public interface IPaymentGatewayProvider
{
    string ProviderKey { get; }
    PaymentProvider Provider { get; }
    Task<GatewayInitResult> InitiatePaymentAsync(GatewayInitRequest request, CancellationToken cancellationToken = default);
    Task<GatewayVerifyResult> VerifyPaymentAsync(GatewayVerifyRequest request, CancellationToken cancellationToken = default);
}
