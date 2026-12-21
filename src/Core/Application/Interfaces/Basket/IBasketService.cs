namespace Application.Interfaces;

/// <summary>
/// Manages a customer's active basket with SQL Server as the authoritative store
/// and Redis as a write-through cache.
/// </summary>
public interface IBasketService
{
    Task<BasketDto> GetBasketAsync(string ownerId);
    Task<BasketDto> AddItemToBasketAsync(string ownerId, long productId, int quantity);
    Task<BasketDto> UpdateItemQuantityAsync(string ownerId, long productId, int quantity);
    Task<BasketDto> RemoveItemFromBasketAsync(string ownerId, long productId);
    Task ClearBasketAsync(string ownerId);
    Task<BasketDto> MergeGuestBasketAsync(string guestId, string userId);
}
