namespace Domain.IRepositories;

public interface IProductRepository : IRepository<Product, long>
{
    Task<IEnumerable<Product>> GetProductsByCategoryAsync(int categoryId);
    Task<IEnumerable<Product>> SearchByNameAsync(string name);
    Task<IEnumerable<Product>> SearchProductsAsync(string searchTerm, int page = 1, int pageSize = 10);
    Task<IEnumerable<Product>> GetProductsByBrandAsync(int brandId);
    Task<IEnumerable<Product>> GetProductsBySupplierAsync(int supplierId);
    Task<IEnumerable<Product>> GetProductsByTagAsync(int tagId);
    Task<IEnumerable<Product>> GetProductsByPriceRangeAsync(decimal minPrice, decimal maxPrice);
    Task<IEnumerable<ProductAttributeValue>> GetAttributeValuesByProductIdAsync(long productId);
    Task<IReadOnlyList<ProductAttributeValue>> GetFilterableAttributeValuesForProductsAsync(IReadOnlyCollection<long> productIds);
    Task<Product?> GetProductWithAttributeValuesAsync(long productId);
    Task<Product?> GetProductDetailsByIdAsync(long productId);
    Task<StorefrontProductDetail?> GetStorefrontProductDetailByIdAsync(long productId);
    Task<Product?> GetProductForUpdateByIdAsync(long productId);
    IQueryable<Product> GetActiveProductsSummaryQuery();
    Task<Dictionary<int, int>> GetProductCountsGroupedByCategoryAsync();
    Task<IReadOnlyList<long>> GetTopDiscountedProductIdsAsync(int take, CancellationToken cancellationToken = default);

}
