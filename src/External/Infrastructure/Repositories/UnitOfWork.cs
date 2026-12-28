using Domain.Entities;
using Domain.IRepositories;

namespace Infrastructure.Repositories;

// Infrastructure Layer
public class UnitOfWork : IUnitOfWork
{
    private readonly AppDbContext _context;
    private readonly IDistributedCache _cache;
    public UnitOfWork(AppDbContext context, IDistributedCache cache)
    {
        _context = context;
        _cache = cache;
        Categories = new CategoryRepository(context);
        Banners = new BannerRepository(context);
        BannerPlacements = new BannerPlacementRepository(context);
        BannerPlacementMaps = new BannerPlacementMapRepository(context);
        CategoryAttributes = new CategoryAttributeRepository(context);
        CategoryAttributeDefinitions = new CategoryAttributeDefinitionRepository(context);
        AttributeDefinitions = new AttributeDefinitionRepository(context);
        Brands = new BrandRepository(context);
        Suppliers = new SupplierRepository(context);
        Users = new UserRepository(context);
        Roles = new RoleRepository(context);
        UserRoles = new UserRoleRepository(context);
        UserAddresses = new UserAddressRepository(context);
        UserActivities = new UserActivityRepository(context);
        Products = new ProductRepository(context);
        ProductAttributes = new ProductAttributeRepository(context);
        ProductDimensions = new ProductDimensionsRepository(context);
        ProductImages = new ProductImageRepository(context);
        ProductContentBlocks = new ProductContentBlockRepository(context);
        ProductReviews = new ProductReviewRepository(context);
        ProductStocks = new ProductStockRepository(context);
        ProductSuppliers = new ProductSupplierRepository(context);
        Tags = new TagRepository(context);
        ProductTags = new ProductTagRepository(context);
        ProductUnitPrices = new ProductUnitPriceRepository(context);
        ProductVariants = new ProductVariantRepository(context);
        StorageSpaces = new StorageSpaceRepository(context);
        StorageZones = new StorageZoneRepository(context);
        Shelves = new ShelfRepository(context);
        Orders = new OrderRepository(context);
        OrderItems = new OrderItemRepository(context);
        Baskets = new BasketRepository(context);
        Promotions = new PromotionRepository(context);
        Payments = new PaymentRepository(context);
        Finance = new FinanceRepository(context);
    }

    public ICategoryRepository Categories { get; }
    public IBannerRepository Banners { get; }
    public IBannerPlacementRepository BannerPlacements { get; }
    public IBannerPlacementMapRepository BannerPlacementMaps { get; }
    public ICategoryAttributeRepository CategoryAttributes { get; }
    public ICategoryAttributeDefinitionRepository CategoryAttributeDefinitions { get; }
    public IAttributeDefinitionRepository AttributeDefinitions { get; }
    public IBrandRepository Brands { get; }
    public ISupplierRepository Suppliers { get; }
    public IUserRepository Users { get; }
    public IRoleRepository Roles { get; }
    public IUserRoleRepository UserRoles { get; }
    public IUserAddressRepository UserAddresses { get; }
    public IUserActivityRepository UserActivities { get; }
    public IProductRepository Products { get; }
    public IProductAttributeRepository ProductAttributes { get; }
    public IProductDimensionsRepository ProductDimensions { get; }
    public IProductImageRepository ProductImages { get; }
    public IProductContentBlockRepository ProductContentBlocks { get; }
    public IProductReviewRepository ProductReviews { get; }
    public IProductStockRepository ProductStocks { get; }
    public IProductSupplierRepository ProductSuppliers { get; }
    public ITagRepository Tags { get; }
    public IProductTagRepository ProductTags { get; }
    public IProductUnitPriceRepository ProductUnitPrices { get; }
    public IProductVariantRepository ProductVariants { get; }
    public IStorageSpaceRepository StorageSpaces { get; }
    public IStorageZoneRepository StorageZones { get; }
    public IShelfRepository Shelves { get; }
    public IOrderRepository Orders { get; }
    public IOrderItemRepository OrderItems { get; }
    public IBasketRepository Baskets { get; }

    public IPromotionRepository Promotions { get; }
    public IPaymentRepository Payments { get; }
    public IFinanceRepository Finance { get; }
    public bool SupportsConcurrentScopes => _context.Database.IsSqlServer();

    public async Task<int> SaveChangesAsync()
    {
        return await _context.SaveChangesAsync();
    }

    public async Task<TResult> ExecuteInTransactionAsync<TResult>(
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (!_context.Database.IsRelational() || _context.Database.CurrentTransaction is not null)
        {
            return await operation(cancellationToken);
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            var result = await operation(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }

    public void Dispose()
    {
        _context.Dispose();
    }
}
