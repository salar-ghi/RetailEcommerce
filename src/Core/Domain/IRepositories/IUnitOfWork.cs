namespace Domain.IRepositories;

// Domain Layer
public interface IUnitOfWork : IDisposable
{
    ICategoryRepository Categories { get; }
    IBannerRepository Banners { get; }
    IBannerPlacementRepository BannerPlacements { get; }
    IBannerPlacementMapRepository BannerPlacementMaps { get; }
    ICategoryAttributeRepository CategoryAttributes { get; }
    ICategoryAttributeDefinitionRepository CategoryAttributeDefinitions { get; }
    IAttributeDefinitionRepository AttributeDefinitions { get; }
    IBrandRepository Brands { get; }
    ISupplierRepository Suppliers { get; }
    IUserRepository Users { get; }
    IRoleRepository Roles { get; }
    IUserRoleRepository UserRoles { get; }
    IUserAddressRepository UserAddresses { get; }
    IUserActivityRepository UserActivities { get; }
    IProductRepository Products { get; }
    IProductAttributeRepository ProductAttributes { get; }
    IProductDimensionsRepository ProductDimensions { get; }
    IProductImageRepository ProductImages { get; }
    IProductContentBlockRepository ProductContentBlocks { get; }
    IProductReviewRepository ProductReviews { get; }
    IProductStockRepository ProductStocks { get; }
    IProductSupplierRepository ProductSuppliers { get; }
    ITagRepository Tags { get; }
    IProductTagRepository ProductTags { get; }
    IProductUnitPriceRepository ProductUnitPrices { get; }
    IProductVariantRepository ProductVariants { get; }
    IStorageSpaceRepository StorageSpaces { get; }
    IStorageZoneRepository StorageZones { get; }
    IShelfRepository Shelves { get; }

    IOrderRepository Orders { get; }
    IOrderItemRepository OrderItems { get; }
    IBasketRepository Baskets { get; }

    IPromotionRepository Promotions { get; }
    IPaymentRepository Payments { get; }
    IFinanceRepository Finance { get; }

    bool SupportsConcurrentScopes => false;

    Task<int> SaveChangesAsync();
    Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default);
}
