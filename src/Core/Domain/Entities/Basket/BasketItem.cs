namespace Domain.Entities;

public class BasketItem : BaseModel<long>
{
    public long BasketId { get; set; }
    public Basket Basket { get; set; } = null!;

    public long ProductId { get; set; }
    public Product Product { get; set; } = null!;

    public int Quantity { get; set; }
    public decimal UnitPriceSnapshot { get; set; }
}
