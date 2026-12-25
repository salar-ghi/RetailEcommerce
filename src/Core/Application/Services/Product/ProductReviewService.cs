using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

public sealed record ReviewSubmissionResult(
    ProductReviewDto Review,
    bool IsUpdated,
    string Message);

public class ProductReviewService
{
    public const int MinCommentLength = 5;
    public const int MaxCommentLength = 1500;
    public const int MaxTitleLength = 150;
    public const int MaxAdminReplyLength = 1000;
    public const string DefaultReviewerName = "کاربر بازار آزاد";
    public const string PendingSubmissionMessage = "دیدگاه شما با موفقیت ثبت شد و پس از تایید مدیر نمایش داده خواهد شد.";
    public const string PendingUpdateMessage = "دیدگاه در حال بررسی شما به‌روزرسانی شد و پس از تایید مدیر نمایش داده خواهد شد.";

    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IHomeCacheService? _homeCacheService;
    private readonly IRedisCacheService? _cacheService;
    private readonly IMemoryCache? _memoryCache;

    public ProductReviewService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IHomeCacheService? homeCacheService = null,
        IRedisCacheService? cacheService = null,
        IMemoryCache? memoryCache = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _homeCacheService = homeCacheService;
        _cacheService = cacheService;
        _memoryCache = memoryCache;
    }

    public async Task<IEnumerable<ProductReviewDto>> GetAllReviewsAsync()
    {
        var reviews = await _unitOfWork.ProductReviews.GetAllAsync();
        return _mapper.Map<IEnumerable<ProductReviewDto>>(reviews);
    }

    public async Task<ProductReviewDto> GetReviewByIdAsync(long id)
    {
        var review = await _unitOfWork.ProductReviews.GetByIdAsync(id);
        return review != null
            ? _mapper.Map<ProductReviewDto>(review)
            : throw new KeyNotFoundException($"Review with ID {id} not found.");
    }

    public async Task<ProductReviewListResponseDto> GetApprovedReviewsPagedAsync(
        long productId,
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var normalizedPage = page > 0 ? page : 1;
        var normalizedPageSize = pageSize > 0 ? Math.Clamp(pageSize, 1, 100) : 10;

        var result = await _unitOfWork.ProductReviews.GetApprovedReviewsPagedAsync(
            productId,
            normalizedPage,
            normalizedPageSize,
            cancellationToken);

        return new ProductReviewListResponseDto
        {
            Items = _mapper.Map<IReadOnlyList<ProductReviewDto>>(result.Items),
            TotalCount = result.TotalCount,
            Page = normalizedPage,
            PageSize = normalizedPageSize,
            AverageRating = result.AverageRating,
            TotalApprovedCount = result.TotalCount,
            RatingDistribution = result.RatingDistribution
        };
    }

    public async Task<AdminProductReviewPagedResultDto> GetAdminReviewsPagedAsync(
        string? status = "Pending",
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var normalizedPage = page > 0 ? page : 1;
        var normalizedPageSize = pageSize > 0 ? Math.Clamp(pageSize, 1, 100) : 20;

        var result = await _unitOfWork.ProductReviews.GetAdminReviewsPagedAsync(
            status,
            search,
            normalizedPage,
            normalizedPageSize,
            cancellationToken);

        return new AdminProductReviewPagedResultDto
        {
            Items = _mapper.Map<IReadOnlyList<ProductReviewDto>>(result.Items),
            TotalCount = result.TotalCount,
            Page = normalizedPage,
            PageSize = normalizedPageSize,
            PendingCount = result.PendingCount
        };
    }

    public async Task<ReviewSubmissionResult> SubmitCustomerReviewAsync(
        long productId,
        string userId,
        string? fallbackClaimName,
        CreateProductReviewRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(userId))
            throw new UnauthorizedAccessException("Authenticated user ID is required.");

        if (productId <= 0)
            throw new ArgumentException("شناسه محصول معتبر نیست.", nameof(productId));

        if (request.Rating is < 1 or > 5)
            throw new ArgumentException("امتیاز باید بین ۱ تا ۵ باشد.", nameof(request.Rating));

        var comment = request.Comment?.Trim() ?? string.Empty;
        if (comment.Length < MinCommentLength)
            throw new ArgumentException($"متن دیدگاه باید حداقل {MinCommentLength} کاراکتر باشد.", nameof(request.Comment));
        if (comment.Length > MaxCommentLength)
            throw new ArgumentException($"متن دیدگاه حداکثر می‌تواند {MaxCommentLength} کاراکتر باشد.", nameof(request.Comment));

        var title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
        if (title != null && title.Length > MaxTitleLength)
            throw new ArgumentException($"عنوان دیدگاه حداکثر می‌تواند {MaxTitleLength} کاراکتر باشد.", nameof(request.Title));

        var product = await _unitOfWork.Products.GetByIdAsync(productId);
        if (product == null || product.IsDeleted)
            throw new KeyNotFoundException($"محصول با شناسه {productId} یافت نشد.");

        var reviewerName = await ResolveReviewerNameAsync(userId, fallbackClaimName);
        var isVerifiedPurchase = await _unitOfWork.ProductReviews.HasVerifiedPurchaseAsync(userId, productId, cancellationToken);

        var existing = await _unitOfWork.ProductReviews.GetExistingByUserAndProductAsync(userId, productId, cancellationToken);
        if (existing != null)
        {
            if (existing.IsApproved || string.Equals(existing.Status, ProductReviewStatus.Approved, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("شما قبلاً برای این محصول دیدگاه ثبت و تایید شده دارید.");
            }

            if (string.Equals(existing.Status, ProductReviewStatus.Pending, StringComparison.OrdinalIgnoreCase))
            {
                existing.Rating = request.Rating;
                existing.Title = title;
                existing.Comment = comment;
                existing.ReviewerName = reviewerName;
                existing.IsVerifiedPurchase = isVerifiedPurchase;
                existing.IsApproved = false;
                existing.Status = ProductReviewStatus.Pending;
                existing.ModifiedTime = DateTime.UtcNow;

                await _unitOfWork.ProductReviews.UpdateAsync(existing);
                await _unitOfWork.SaveChangesAsync();

                return new ReviewSubmissionResult(_mapper.Map<ProductReviewDto>(existing), true, PendingUpdateMessage);
            }
        }

        var now = DateTime.UtcNow;
        var review = new ProductReview
        {
            ProductId = productId,
            UserId = userId,
            ReviewerName = reviewerName,
            Title = title,
            Rating = request.Rating,
            Comment = comment,
            IsApproved = false,
            IsVerifiedPurchase = isVerifiedPurchase,
            Status = ProductReviewStatus.Pending,
            CreatedTime = now,
            ModifiedTime = now,
            ModifiedBy = string.Empty
        };

        await _unitOfWork.ProductReviews.AddAsync(review);
        await _unitOfWork.SaveChangesAsync();

        var dto = _mapper.Map<ProductReviewDto>(review);
        dto.ProductName = product.Name;
        return new ReviewSubmissionResult(dto, false, PendingSubmissionMessage);
    }

    public async Task<ProductReviewDto> ModerateReviewAsync(
        long id,
        ModerateReviewRequest request,
        string moderatorUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedStatus = request.Status?.Trim().ToLowerInvariant() switch
        {
            "approved" => ProductReviewStatus.Approved,
            "rejected" => ProductReviewStatus.Rejected,
            _ => throw new ArgumentException("وضعیت بررسی باید Approved یا Rejected باشد.", nameof(request.Status))
        };

        var adminReply = string.IsNullOrWhiteSpace(request.AdminReply) ? null : request.AdminReply.Trim();
        if (adminReply != null && adminReply.Length > MaxAdminReplyLength)
            throw new ArgumentException($"پاسخ مدیر حداکثر می‌تواند {MaxAdminReplyLength} کاراکتر باشد.", nameof(request.AdminReply));

        var review = await _unitOfWork.ProductReviews.GetByIdAsync(id);
        if (review == null || review.IsDeleted)
            throw new KeyNotFoundException($"دیدگاه با شناسه {id} یافت نشد.");

        var now = DateTime.UtcNow;
        review.Status = normalizedStatus;
        review.IsApproved = normalizedStatus == ProductReviewStatus.Approved;
        review.AdminReply = adminReply;
        review.ModeratedByUserId = moderatorUserId;
        review.ModeratedAtUtc = now;
        review.ModifiedTime = now;

        await _unitOfWork.ProductReviews.UpdateAsync(review);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(review.ProductId, _homeCacheService, _cacheService, _memoryCache);

        return _mapper.Map<ProductReviewDto>(review);
    }

    public async Task AddReviewAsync(ProductReviewDto reviewDto)
    {
        var review = _mapper.Map<ProductReview>(reviewDto);
        review.IsApproved = false;
        review.Status = ProductReviewStatus.Pending;
        if (string.IsNullOrWhiteSpace(review.ReviewerName))
            review.ReviewerName = DefaultReviewerName;
        await _unitOfWork.ProductReviews.AddAsync(review);
        await _unitOfWork.SaveChangesAsync();
        reviewDto.Id = review.Id;
        reviewDto.IsApproved = review.IsApproved;
        reviewDto.Status = review.Status;
    }

    public async Task UpdateReviewAsync(ProductReviewDto reviewDto)
    {
        var review = await _unitOfWork.ProductReviews.GetByIdAsync(reviewDto.Id);
        if (review != null)
        {
            _mapper.Map(reviewDto, review);
            await _unitOfWork.ProductReviews.UpdateAsync(review);
            await _unitOfWork.SaveChangesAsync();
            await ProductStockHelper.InvalidateProductCachesAsync(review.ProductId, _homeCacheService, _cacheService, _memoryCache);
        }
        else
        {
            throw new KeyNotFoundException($"Review with ID {reviewDto.Id} not found.");
        }
    }

    public async Task DeleteReviewAsync(long id)
    {
        var review = await _unitOfWork.ProductReviews.GetByIdAsync(id);
        if (review != null)
        {
            await _unitOfWork.ProductReviews.DeleteAsync(review);
            await _unitOfWork.SaveChangesAsync();
            await ProductStockHelper.InvalidateProductCachesAsync(review.ProductId, _homeCacheService, _cacheService, _memoryCache);
        }
    }

    public Task DeleteReviewAsync(int id) => DeleteReviewAsync((long)id);

    public async Task<IEnumerable<ProductReviewDto>> SearchReviewsByProductIdAsync(int productId)
    {
        var reviews = await _unitOfWork.ProductReviews.GetByProductIdAsync(productId);
        return _mapper.Map<IEnumerable<ProductReviewDto>>(reviews);
    }

    public async Task<IEnumerable<ProductReviewDto>> SearchReviewsByRatingAsync(int minRating, int maxRating)
    {
        var reviews = await _unitOfWork.ProductReviews.SearchByRatingAsync(minRating, maxRating);
        return _mapper.Map<IEnumerable<ProductReviewDto>>(reviews);
    }

    private async Task<string> ResolveReviewerNameAsync(string userId, string? fallbackClaimName)
    {
        var user = await _unitOfWork.Users.GetByIdAsync(userId);
        if (user != null)
        {
            var fullName = $"{user.FirstName} {user.LastName}".Trim();
            if (!string.IsNullOrWhiteSpace(fullName))
                return Truncate(fullName, 120);
            if (!string.IsNullOrWhiteSpace(user.Username))
                return Truncate(user.Username.Trim(), 120);
        }

        if (!string.IsNullOrWhiteSpace(fallbackClaimName))
            return Truncate(fallbackClaimName.Trim(), 120);

        return DefaultReviewerName;
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
