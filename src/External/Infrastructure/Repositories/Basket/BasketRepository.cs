namespace Infrastructure.Repositories;

public class BasketRepository : Repository<Basket, long>, IBasketRepository
{
    public BasketRepository(AppDbContext context) : base(context) { }

    public async Task<Basket?> GetByOwnerIdWithItemsAsync(string ownerId)
    {
        return await _context.Baskets
            .AsNoTracking()
            .Where(b => b.OwnerId == ownerId && !b.IsDeleted)
            .Include(b => b.Items.Where(i => !i.IsDeleted))
                .ThenInclude(i => i.Product)
                    .ThenInclude(p => p.Images.Where(img => !img.IsDeleted))
            .FirstOrDefaultAsync();
    }

    public async Task<Basket?> GetByOwnerIdForUpdateAsync(string ownerId)
    {
        return await _context.Baskets
            .AsTracking()
            .Where(b => b.OwnerId == ownerId && !b.IsDeleted)
            .Include(b => b.Items)
            .FirstOrDefaultAsync();
    }

    public async Task<Basket?> GetByOwnerIdForUpdateIncludingDeletedAsync(string ownerId)
    {
        return await _context.Baskets
            .AsTracking()
            .Where(b => b.OwnerId == ownerId)
            .OrderBy(b => b.IsDeleted ? 1 : 0)
            .ThenByDescending(b => b.Id)
            .Include(b => b.Items)
            .FirstOrDefaultAsync();
    }

    public void RemoveItem(BasketItem item)
    {
        _context.BasketItems.Remove(item);
    }
}
