namespace Application.Interfaces;

public interface IProductService
{
    Task<IEnumerable<ProductDto>> GetAllProductsAsync();
    Task<IReadOnlyList<ProductCardDto>> GetAllProductCardsAsync();
    Task<IReadOnlyList<ProductCardDto>> GetAllProductCardsSlimAsync() => GetAllProductCardsAsync();
    Task<ProductCatalogPagedResultDto> GetProductCardsPagedAsync(ProductCatalogQueryParams query);
    Task<ProductCatalogPagedResultDto> GetProductCardsPagedSlimAsync(ProductCatalogQueryParams query) => GetProductCardsPagedAsync(query);
    Task<ProductDto> GetProductByIdAsync(int id);
    Task<ProductDto> GetProductDetailByIdAsync(int id);
    Task<ProductDto> GetProductAdminDetailByIdAsync(int id) => GetProductByIdAsync(id);
    Task<IEnumerable<ProductDto>> GetProductsByCategory(string categoryName);
    Task<IEnumerable<ProductDto>> GetDiscountedProductsAsync(int take = 10);
    Task<IReadOnlyList<HomeProductSummaryDto>> GetHomeCategoryProductsAsync(string categoryName, int take = 10, bool orderByNewest = false);
    Task<IReadOnlyList<HomeProductSummaryDto>> GetHomeDiscountedProductsAsync(int take = 10);
    Task<IReadOnlyList<ProductCardDto>> GetHomeCategoryProductCardsAsync(string categoryName, int take = 10, bool orderByNewest = false);
    Task<IReadOnlyList<ProductCardDto>> GetHomeCategoryProductCardsSlimAsync(string categoryName, int take = 10, bool orderByNewest = false) => GetHomeCategoryProductCardsAsync(categoryName, take, orderByNewest);
    Task<IReadOnlyList<ProductCardDto>> GetHomeDiscountedProductCardsAsync(int take = 10);
    Task<IReadOnlyList<ProductCardDto>> GetHomeDiscountedProductCardsSlimAsync(int take = 10) => GetHomeDiscountedProductCardsAsync(take);
    Task<IReadOnlyList<ProductCardDto>> GetHomeNewestProductCardsSlimAsync(int take = 10) => Task.FromResult<IReadOnlyList<ProductCardDto>>(Array.Empty<ProductCardDto>());

    Task<ProductDto> AddProductAsync(CreateProductRequest dto);
    Task<ProductDto> UpdateProductAsync(int id, UpdateProductRequest dto);
    Task DeleteProductAsync(int id);
    Task<IReadOnlyList<ProductCardDto>> SearchProductsByNameAsync(string name, int page = 1, int pageSize = 24);
    Task<IReadOnlyList<ProductCardDto>> SearchProductsByPriceRangeAsync(decimal minPrice, decimal maxPrice, int page = 1, int pageSize = 24);
    Task<IReadOnlyList<ProductCardDto>> SearchProductsByCategoryAsync(int categoryId, int page = 1, int pageSize = 24);
    Task<GlobalSearchResponseDto> GlobalSearchAsync(string? query, int limit = 8, CancellationToken cancellationToken = default)
        => Task.FromResult(new GlobalSearchResponseDto { Query = query?.Trim() ?? string.Empty });
    Task<IEnumerable<ProductAttributeValueDto>> GetProductAttributeValuesAsync(long productId);
    Task SaveProductAttributeValuesAsync(long productId, List<ProductAttributeValueDto> values);
    Task<IReadOnlyList<ProductContentBlockDto>> GetProductContentBlocksAsync(long productId);
    Task<IReadOnlyList<ProductContentBlockDto>> SaveProductContentBlocksAsync(long productId, List<ProductContentBlockDto> contentBlocks);
    Task<ProductDto> UpdatePricingStrategyAsync(long productId, string pricingStrategy);
}
