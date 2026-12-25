namespace Domain.Entities;

public static class ProductReviewStatus
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
}

public class ProductReview : BaseModel<long>
{
    public long ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;
    public string ReviewerName { get; set; } = string.Empty;
    public string? Title { get; set; }
    public int Rating { get; set; }
    public string Comment { get; set; } = string.Empty;
    public bool IsApproved { get; set; }
    public bool IsVerifiedPurchase { get; set; }
    public string Status { get; set; } = ProductReviewStatus.Pending;
    public string? AdminReply { get; set; }
    public string? ModeratedByUserId { get; set; }
    public DateTime? ModeratedAtUtc { get; set; }
}
