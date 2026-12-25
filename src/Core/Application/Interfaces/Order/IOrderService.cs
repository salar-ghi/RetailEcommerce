namespace Application.Interfaces;

public interface IOrderService
{
    Task<OrderDto> CreateStorefrontOrderAsync(CreateStorefrontOrderRequest request);
    Task<StorefrontOrderResponseDto> CreateStorefrontOrderCheckoutAsync(CreateStorefrontOrderRequest request, CancellationToken cancellationToken = default);
    Task<OrderDto> CreateManualOrderAsync(CreateManualOrderRequest request);
    Task<OrderDto> GetOrderAsync(string userId, string orderId);
    Task<OrderDto> GetOrderByIdAsync(string orderId);
    Task<IEnumerable<OrderDto>> GetUserOrdersAsync(string userId);
    Task<IEnumerable<OrderDto>> ListOrdersAsync();
    Task<OrderPagedResultDto> ListOrdersPagedAsync(OrderQueryParams query, CancellationToken cancellationToken = default);
    Task<OrderAnalyticsDto> GetOrderAnalyticsAsync(OrderAnalyticsQueryParams query, CancellationToken cancellationToken = default);
    Task<CustomerSegmentsResponseDto> GetCustomerSegmentsAsync(CustomerSegmentsQueryParams query, CancellationToken cancellationToken = default);
    Task UpdateOrderStatusAsync(string orderId, OrderStatus status);
    Task<OrderDto> UpdateManualOrderAsync(string orderId, UpdateManualOrderRequest request);
    Task CancelOrderAsync(string orderId);
    Task<int> ReleaseExpiredReservationsAsync(CancellationToken cancellationToken = default);
    Task<IEnumerable<OrderDto>> GetOrdersByUserIdAsync(string userId);
    Task CreateReturnAsync(CreateReturnRequest request);
    Task<IEnumerable<OrderDto>> ListReturnsAsync();
}
