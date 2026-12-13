namespace Infrastructure.Repositories;

public class CategoryRepository : Repository<Category, int>, ICategoryRepository
{
    public CategoryRepository(AppDbContext context) : base(context) { }


    public async Task GetCategoriesWithProductAndBrand()
    {
        var result = await _context.Categories
            .AsNoTracking()
            .Select(c => new 
            { 
                categoryId = c.Id,
                categoryName = c.Name,
                productCount = c.Products.Count(),
                Brands = c.Products.Select(p => new
                {
                    brandId = p.Brand.Id,
                    brandName = p.Brand.Name,
                }).Distinct().ToList()
            }).ToListAsync();
    }
    public async Task<IEnumerable<Category>> SearchByNameAsync(string name)
    {
        return await _context.Categories
            .Where(c => c.Name.Contains(name))
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<Category>> SearchByDescriptionAsync(string description)
    {
        return await _context.Categories
            .Where(c => c.Description.Contains(description))
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<bool> ExistsByNameAsync(string normalizedName, int? excludedId = null)
    {
        return await _context.Categories
            .AsNoTracking()
            .AnyAsync(category =>
                !category.IsDeleted &&
                (excludedId == null || category.Id != excludedId.Value) &&
                category.Name.Trim().ToLower() == normalizedName);
    }

    public async Task<IReadOnlyList<int>> GetCategoryAndAncestorIdsAsync(
        int categoryId,
        CancellationToken cancellationToken = default)
    {
        var nodes = await _context.Categories
            .AsNoTracking()
            .Where(c => !c.IsDeleted)
            .Select(c => new { c.Id, c.ParentId })
            .ToDictionaryAsync(c => c.Id, c => c.ParentId, cancellationToken);

        if (!nodes.ContainsKey(categoryId))
            return Array.Empty<int>();

        var chain = new List<int>();
        var visited = new HashSet<int>();
        int? current = categoryId;

        while (current.HasValue && visited.Add(current.Value) && nodes.TryGetValue(current.Value, out var parentId))
        {
            chain.Add(current.Value);
            current = parentId;
        }

        return chain;
    }
}
