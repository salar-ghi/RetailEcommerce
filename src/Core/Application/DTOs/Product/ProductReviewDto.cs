using System.ComponentModel.DataAnnotations;
using Domain.Entities;

namespace Application.DTOs;

public class ProductReviewDto
{
    public long Id { get; set; }
    public long ProductId { get; set; }
    public string? ProductName { get; set; }
    public string? UserId { get; set; }
    public string ReviewerName { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string Comment { get; set; } = string.Empty;
    public int Rating { get; set; }
    public bool IsApproved { get; set; }
    public bool IsVerifiedPurchase { get; set; }
    public string Status { get; set; } = ProductReviewStatus.Pending;
    public string? AdminReply { get; set; }
    public string? ModeratedByUserId { get; set; }
    public DateTime? ModeratedAtUtc { get; set; }
    public DateTime ReviewDate { get; set; }
}

public sealed class CreateProductReviewRequest
{
    public long ProductId { get; set; }

    [Range(1, 5, ErrorMessage = "امتیاز باید بین ۱ تا ۵ باشد.")]
    public int Rating { get; set; }

    [MaxLength(150, ErrorMessage = "عنوان دیدگاه حداکثر می‌تواند ۱۵۰ کاراکتر باشد.")]
    public string? Title { get; set; }

    [Required(ErrorMessage = "متن دیدگاه الزامی است.")]
    [MinLength(5, ErrorMessage = "متن دیدگاه باید حداقل ۵ کاراکتر باشد.")]
    [MaxLength(1500, ErrorMessage = "متن دیدگاه حداکثر می‌تواند ۱۵۰۰ کاراکتر باشد.")]
    public string Comment { get; set; } = string.Empty;
}

public sealed class ModerateReviewRequest
{
    [Required(ErrorMessage = "وضعیت بررسی الزامی است.")]
    public string Status { get; set; } = string.Empty; // Approved | Rejected

    [MaxLength(1000, ErrorMessage = "پاسخ مدیر حداکثر می‌تواند ۱۰۰۰ کاراکتر باشد.")]
    public string? AdminReply { get; set; }
}

public sealed class ProductReviewListResponseDto
{
    public IReadOnlyList<ProductReviewDto> Items { get; set; } = Array.Empty<ProductReviewDto>();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages => PageSize > 0 ? (int)Math.Ceiling((double)TotalCount / PageSize) : 0;
    public decimal AverageRating { get; set; }
    public int TotalApprovedCount { get; set; }
    public Dictionary<int, int> RatingDistribution { get; set; } = new()
    {
        [5] = 0,
        [4] = 0,
        [3] = 0,
        [2] = 0,
        [1] = 0
    };
}

public sealed class AdminProductReviewPagedResultDto
{
    public IReadOnlyList<ProductReviewDto> Items { get; set; } = Array.Empty<ProductReviewDto>();
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages => PageSize > 0 ? (int)Math.Ceiling((double)TotalCount / PageSize) : 0;
    public int PendingCount { get; set; }
}
