namespace Application.Interfaces;

public interface IProductService
{
    Task<IEnumerable<ProductDto>> GetAllProductsAsync();
    Task<ProductDto> GetProductByIdAsync(int id);
    Task<ProductDto> GetProductDetailByIdAsync(int id);
    Task<IEnumerable<ProductDto>> GetProductsByCategory(string categoryName);
    Task<IEnumerable<ProductDto>> GetDiscountedProductsAsync(int take = 10);
    Task<IReadOnlyList<HomeProductSummaryDto>> GetHomeCategoryProductsAsync(string categoryName, int take = 10, bool orderByNewest = false);
    Task<IReadOnlyList<HomeProductSummaryDto>> GetHomeDiscountedProductsAsync(int take = 10);

    Task<ProductDto> AddProductAsync(CreateProductRequest dto);
    Task<ProductDto> UpdateProductAsync(int id, UpdateProductRequest dto);
    Task DeleteProductAsync(int id);
    Task<IEnumerable<ProductDto>> SearchProductsByNameAsync(string name, int page = 1, int pageSize = 10);
    Task<IEnumerable<ProductDto>> SearchProductsByPriceRangeAsync(decimal minPrice, decimal maxPrice);
    Task<IEnumerable<ProductDto>> SearchProductsByCategoryAsync(int categoryId);
    Task<IEnumerable<ProductAttributeValueDto>> GetProductAttributeValuesAsync(long productId);
    Task SaveProductAttributeValuesAsync(long productId, List<ProductAttributeValueDto> values);
}
