namespace Domain.IRepositories;

public interface IPaymentRepository : IRepository<Payment, string>
{
    Task<Payment> GetByTransactionIdAsync(string transactionId);
    Task<Payment?> GetByAuthorityAsync(string authority, bool asNoTracking = true, CancellationToken cancellationToken = default);
    Task<Payment?> GetByIdForUpdateAsync(string id, CancellationToken cancellationToken = default);
    Task<IEnumerable<Payment>> GetByOrderIdAsync(string orderId);
}
