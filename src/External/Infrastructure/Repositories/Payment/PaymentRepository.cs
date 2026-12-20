namespace Infrastructure.Repositories;

public class PaymentRepository : Repository<Payment, string>, IPaymentRepository
{
    public PaymentRepository(AppDbContext context) : base(context) { }

    public async Task<Payment> GetByTransactionIdAsync(string transactionId)
    {
        return await _context
            .Payments
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.TransactionId == transactionId);
    }

    public async Task<Payment?> GetByAuthorityAsync(string authority, bool asNoTracking = true, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(authority)) return null;
        var normalized = authority.Trim();
        var query = _context.Payments
            .Include(p => p.Order)
                .ThenInclude(o => o.Items)
            .Include(p => p.Order)
                .ThenInclude(o => o.Payments)
            .Where(p => p.Authority == normalized && !p.IsDeleted);

        return await (asNoTracking ? query.AsNoTracking() : query.AsTracking())
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Payment?> GetByIdForUpdateAsync(string id, CancellationToken cancellationToken = default)
    {
        return await _context.Payments
            .AsTracking()
            .Include(p => p.Order)
                .ThenInclude(o => o.Items)
            .Include(p => p.Order)
                .ThenInclude(o => o.Payments)
            .FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted, cancellationToken);
    }

    public async Task<IEnumerable<Payment>> GetByOrderIdAsync(string orderId)
    {
        return await _context
            .Payments
            .AsNoTracking()
            .Where(p => p.OrderId == orderId)
            .ToListAsync();
    }
}
