namespace Domain.IRepositories;

public interface IBasketRepository : IRepository<Basket, long>
{
    Task<Basket?> GetByOwnerIdWithItemsAsync(string ownerId);
    Task<Basket?> GetByOwnerIdForUpdateAsync(string ownerId);
    Task<Basket?> GetByOwnerIdForUpdateIncludingDeletedAsync(string ownerId);
    void RemoveItem(BasketItem item);
}
