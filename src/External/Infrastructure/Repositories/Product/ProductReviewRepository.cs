using Domain.Enums;

namespace Infrastructure.Repositories;

public class ProductReviewRepository : Repository<ProductReview, long>, IProductReviewRepository
{
    public ProductReviewRepository(AppDbContext context) : base(context) { }

    public async Task<IEnumerable<ProductReview>> GetByProductIdAsync(int productId)
    {
        return await _context.ProductReviews
            .AsNoTracking()
            .Where(pr => !pr.IsDeleted &&
                         pr.ProductId == productId &&
                         pr.IsApproved &&
                         pr.Status == ProductReviewStatus.Approved)
            .OrderByDescending(pr => pr.CreatedTime)
            .ThenByDescending(pr => pr.Id)
            .ToListAsync();
    }

    public async Task<IEnumerable<ProductReview>> SearchByRatingAsync(int minRating, int maxRating)
    {
        return await _context.ProductReviews
            .AsNoTracking()
            .Where(pr => !pr.IsDeleted &&
                         pr.IsApproved &&
                         pr.Status == ProductReviewStatus.Approved &&
                         pr.Rating >= minRating &&
                         pr.Rating <= maxRating)
            .OrderByDescending(pr => pr.CreatedTime)
            .ThenByDescending(pr => pr.Id)
            .ToListAsync();
    }

    public async Task<ApprovedReviewsPageResult> GetApprovedReviewsPagedAsync(
        long productId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var baseQuery = _context.ProductReviews
            .AsNoTracking()
            .Where(pr => !pr.IsDeleted &&
                         pr.ProductId == productId &&
                         pr.IsApproved &&
                         pr.Status == ProductReviewStatus.Approved);

        var ratingCounts = await baseQuery
            .GroupBy(pr => pr.Rating)
            .Select(g => new { Rating = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var distribution = new Dictionary<int, int>
        {
            [5] = 0,
            [4] = 0,
            [3] = 0,
            [2] = 0,
            [1] = 0
        };

        var totalCount = 0;
        var ratingSum = 0;
        foreach (var row in ratingCounts)
        {
            if (row.Rating is >= 1 and <= 5)
            {
                distribution[row.Rating] = row.Count;
                totalCount += row.Count;
                ratingSum += row.Rating * row.Count;
            }
        }

        var average = totalCount > 0
            ? Math.Round((decimal)ratingSum / totalCount, 2, MidpointRounding.AwayFromZero)
            : 0m;

        var items = totalCount > 0
            ? await baseQuery
                .OrderByDescending(pr => pr.CreatedTime)
                .ThenByDescending(pr => pr.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken)
            : new List<ProductReview>();

        return new ApprovedReviewsPageResult(items, totalCount, average, distribution);
    }

    public async Task<AdminReviewsPageResult> GetAdminReviewsPagedAsync(
        string? status,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var allNonDeleted = _context.ProductReviews
            .AsNoTracking()
            .Where(pr => !pr.IsDeleted);

        var pendingCount = await allNonDeleted
            .CountAsync(pr => pr.Status == ProductReviewStatus.Pending, cancellationToken);

        var query = allNonDeleted
            .Include(pr => pr.Product)
            .AsQueryable();

        var normalizedStatus = status?.Trim();
        if (!string.IsNullOrWhiteSpace(normalizedStatus) &&
            !string.Equals(normalizedStatus, "All", StringComparison.OrdinalIgnoreCase))
        {
            var statusCanonical = normalizedStatus.ToLowerInvariant() switch
            {
                "pending" => ProductReviewStatus.Pending,
                "approved" => ProductReviewStatus.Approved,
                "rejected" => ProductReviewStatus.Rejected,
                _ => normalizedStatus
            };

            query = query.Where(pr => pr.Status == statusCanonical);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(pr =>
                pr.Comment.ToLower().Contains(term) ||
                (pr.Title != null && pr.Title.ToLower().Contains(term)) ||
                pr.ReviewerName.ToLower().Contains(term) ||
                (pr.Product != null && pr.Product.Name.ToLower().Contains(term)));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(pr => pr.Status == ProductReviewStatus.Pending ? 1 : 0)
            .ThenByDescending(pr => pr.CreatedTime)
            .ThenByDescending(pr => pr.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new AdminReviewsPageResult(items, totalCount, pendingCount);
    }

    public async Task<ProductReview?> GetExistingByUserAndProductAsync(
        string userId,
        long productId,
        CancellationToken cancellationToken = default)
    {
        return await _context.ProductReviews
            .AsTracking()
            .Where(pr => !pr.IsDeleted && pr.UserId == userId && pr.ProductId == productId)
            .OrderByDescending(pr => pr.Status == ProductReviewStatus.Approved ? 2 : pr.Status == ProductReviewStatus.Pending ? 1 : 0)
            .ThenByDescending(pr => pr.CreatedTime)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> HasVerifiedPurchaseAsync(
        string userId,
        long productId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId) || productId <= 0)
            return false;

        return await _context.Orders
            .AsNoTracking()
            .AnyAsync(o =>
                !o.IsDeleted &&
                o.CustomerId == userId &&
                o.Status != OrderStatus.Cancelled &&
                (o.PaymentDate != null ||
                 o.Status == OrderStatus.Processing ||
                 o.Status == OrderStatus.Shipped ||
                 o.Status == OrderStatus.Delivered ||
                 o.Payments.Any(p => !p.IsDeleted && p.Status == PaymentStatus.Completed)) &&
                o.Items.Any(i => !i.IsDeleted && i.ProductId == productId),
                cancellationToken);
    }
}
