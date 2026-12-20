namespace Domain.Enums;

public enum OrderStatus
{
    Pending,
    Processing,
    Shipped,
    Delivered,
    Completed,
    Cancelled,
    Rejected,
    Returned,
    PartiallyReturned,
    PendingPayment,
    PaymentFailed
}
