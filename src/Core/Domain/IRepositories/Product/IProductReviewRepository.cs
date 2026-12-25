namespace Domain.IRepositories;

public sealed record ApprovedReviewsPageResult(
    IReadOnlyList<ProductReview> Items,
    int TotalCount,
    decimal AverageRating,
    Dictionary<int, int> RatingDistribution);

public sealed record AdminReviewsPageResult(
    IReadOnlyList<ProductReview> Items,
    int TotalCount,
    int PendingCount);

public interface IProductReviewRepository : IRepository<ProductReview, long>
{
    Task<IEnumerable<ProductReview>> GetByProductIdAsync(int productId);
    Task<IEnumerable<ProductReview>> SearchByRatingAsync(int minRating, int maxRating);

    Task<ApprovedReviewsPageResult> GetApprovedReviewsPagedAsync(
        long productId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new ApprovedReviewsPageResult(
            Array.Empty<ProductReview>(),
            0,
            0m,
            new Dictionary<int, int> { [5] = 0, [4] = 0, [3] = 0, [2] = 0, [1] = 0 }));

    Task<AdminReviewsPageResult> GetAdminReviewsPagedAsync(
        string? status,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
        => Task.FromResult(new AdminReviewsPageResult(Array.Empty<ProductReview>(), 0, 0));

    Task<ProductReview?> GetExistingByUserAndProductAsync(
        string userId,
        long productId,
        CancellationToken cancellationToken = default)
        => Task.FromResult<ProductReview?>(null);

    Task<bool> HasVerifiedPurchaseAsync(
        string userId,
        long productId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(false);
}
