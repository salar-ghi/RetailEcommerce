namespace Domain.Entities;

public class Basket : BaseModel<long>
{
    public string OwnerId { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }

    public ICollection<BasketItem> Items { get; set; } = new List<BasketItem>();
}
