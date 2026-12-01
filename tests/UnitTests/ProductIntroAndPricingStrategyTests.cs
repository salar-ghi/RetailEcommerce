using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;

namespace UnitTests;

public class ProductIntroAndPricingStrategyTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly Mock<IImageHelper> _mockImageHelper;
    private readonly ProductService _productService;
    private readonly CategoryService _categoryService;
    private readonly InventoryService _inventoryService;
    private readonly BasketService _basketService;
    private readonly OrderService _orderService;
    private readonly Dictionary<string, object?> _basketStore = new(StringComparer.Ordinal);

    private sealed class SqliteTestAppDbContext : AppDbContext
    {
        public SqliteTestAppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    var colType = property.GetColumnType();
                    if (!string.IsNullOrEmpty(colType) && colType.Contains("max", StringComparison.OrdinalIgnoreCase))
                    {
                        property.SetColumnType(property.ClrType == typeof(byte[]) ? "BLOB" : "TEXT");
                    }

                    if (property.IsConcurrencyToken && property.ClrType == typeof(byte[]))
                    {
                        property.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
                        property.SetDefaultValueSql("X'01'");
                    }
                }
            }
        }
    }

    public ProductIntroAndPricingStrategyTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        _dbContext = new SqliteTestAppDbContext(options);
        _dbContext.Database.EnsureCreated();

        var mockDistributedCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockDistributedCache.Object);

        var config = new TypeAdapterConfig();
        new ProductMappingProfile().Register(config);
        new CategoryMappingProfile().Register(config);
        new BrandMappingProfile().Register(config);
        new OrderMappingProfile().Register(config);
        new PaymentMappingProfile().Register(config);
        new UserMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);

        _mockImageHelper = new Mock<IImageHelper>();
        _mockImageHelper
            .Setup(x => x.SaveBase64Image(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((string _, string subFolder, string prefix) =>
                $"{subFolder.Trim('/')}/{prefix}_{Guid.NewGuid():N}.webp");
        _mockImageHelper
            .Setup(x => x.NormalizeMediaPath(It.IsAny<string?>()))
            .Returns((string? url) => string.IsNullOrWhiteSpace(url) || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? null
                : url.Trim().Replace('\\', '/').TrimStart('/'));
        _mockImageHelper
            .Setup(x => x.GetThumbnailUrl(It.IsAny<string?>()))
            .Returns((string? url) => string.IsNullOrWhiteSpace(url)
                ? null
                : url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)
                    ? url[..^5] + "_thumb.webp"
                    : url);

        var mockRedisCache = new Mock<IRedisCacheService>();
        mockRedisCache
            .Setup(c => c.GetCachedDataAsync<BasketDto>(It.IsAny<string>()))
            .Returns((string key) => Task.FromResult(_basketStore.TryGetValue(key, out var val) ? (BasketDto)val! : null!));
        mockRedisCache
            .Setup(c => c.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<BasketDto>(), It.IsAny<TimeSpan>()))
            .Returns((string key, BasketDto value, TimeSpan _) =>
            {
                _basketStore[key] = value;
                return Task.CompletedTask;
            });
        mockRedisCache
            .Setup(c => c.RemoveCachedDataAsync(It.IsAny<string>()))
            .Returns((string key) =>
            {
                _basketStore.Remove(key);
                return Task.CompletedTask;
            });

        var mockCurrentUser = new Mock<ICurrentUserService>();
        var mockFinanceService = new Mock<IFinanceService>();
        var categoryAttributeService = new CategoryAttributeService(_unitOfWork, _mapper);

        _productService = new ProductService(_unitOfWork, _mapper, _mockImageHelper.Object);
        _categoryService = new CategoryService(_unitOfWork, mockCurrentUser.Object, _mapper, _mockImageHelper.Object, null, categoryAttributeService);
        _inventoryService = new InventoryService(_unitOfWork);
        _basketService = new BasketService(_unitOfWork.Products, mockRedisCache.Object);
        _orderService = new OrderService(_unitOfWork, _basketService, _mapper, mockRedisCache.Object, mockFinanceService.Object);
    }

    private async Task<(Category Category, Brand Brand, Supplier Supplier, User Customer)> SeedReferenceDataAsync()
    {
        var category = new Category
        {
            Name = "عطر و ادکلن",
            Description = "Perfumes",
            ImageUrl = "images/categories/perfume.webp"
        };
        var brand = new Brand
        {
            Name = "Dior",
            Description = "Luxury Fragrance",
            ImageUrl = "images/brands/dior.webp"
        };
        var customer = new User
        {
            Id = "user-perfume-1",
            FirstName = "Ali",
            LastName = "Rezaei",
            Username = "alirezaei",
            Email = "ali@example.com",
            PhoneNumber = "09120000000",
            PasswordHash = "hash",
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            IsActive = true
        };
        var supplier = new Supplier
        {
            Name = "Main Perfume Supplier",
            Email = "supplier@example.com",
            Info = "Primary perfume supplier",
            Phone = "02188888888",
            Address = "Tehran",
            UserId = customer.Id
        };

        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Users.Add(customer);
        _dbContext.Suppliers.Add(supplier);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        return (category, brand, supplier, customer);
    }

    [Fact]
    public async Task AddUpdateAndSaveContentBlocks_PersistsReordersDeletesAndTransfersToProductCards_OnRelationalSqlite()
    {
        // Arrange
        var (category, brand, supplier, _) = await SeedReferenceDataAsync();

        var createRequest = new CreateProductRequest
        {
            Name = "Sauvage Parfum",
            Description = "Fallback short description",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "latest",
            CoverImage = "/images/products/sauvage.webp",
            Images = new List<string> { "/images/products/sauvage.webp" },
            Prices = new List<PriceDto>
            {
                new()
                {
                    Amount = 120m,
                    CostPrice = 80m,
                    Currency = "USD",
                    Quantity = 10,
                    EffectiveDate = DateTime.UtcNow.AddDays(-5)
                }
            },
            ContentBlocks = new List<ProductContentBlockDto>
            {
                new() { Id = "blk-1", Type = "header", Text = "Scent Pyramid", SortOrder = 0 },
                new() { Id = "blk-2", Type = "text", Text = "Rich bergamot opening with warm vanilla and sandalwood base notes.", SortOrder = 1 },
                new() { Id = "blk-3", Type = "image", Image = "/images/products/introduction/notes.webp", Caption = "Key notes", SortOrder = 2 },
                new() { Id = "blk-4", Type = "quote", Text = "Crafted for bold evenings.", SortOrder = 3 },
                new() { Id = "blk-5", Type = "image", Image = "data:image/png;base64,AAAA", Caption = "Bottle detail", SortOrder = 4 }
            }
        };

        // Act 1: Create product with introduction blocks
        var created = await _productService.AddProductAsync(createRequest);
        _dbContext.ChangeTracker.Clear();

        // Assert 1: Saved & normalized correctly on ProductDto + ProductCardDto + CategoryPageDataDto
        var fetched = await _productService.GetProductByIdAsync((int)created.Id);
        Assert.NotNull(fetched);
        Assert.Equal(5, fetched.ContentBlocks.Count);
        Assert.Equal(new[] { "heading", "paragraph", "image", "quote", "image" }, fetched.ContentBlocks.Select(b => b.Type).ToArray());
        Assert.Equal("images/products/introduction/notes.webp", fetched.ContentBlocks[2].Image);
        Assert.Equal("images/products/introduction/notes.webp", fetched.ContentBlocks[2].ImageUrl);
        Assert.StartsWith("images/products/introduction/product-introduction_", fetched.ContentBlocks[4].Image);
        Assert.Contains("Scent Pyramid", fetched.IntroSummary);

        var pagedCards = await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams { CategorySlug = "perfume" });
        var card = Assert.Single(pagedCards.Items);
        Assert.True(card.HasIntroduction);
        Assert.Equal("latest", card.PricingStrategy);
        Assert.Contains("Scent Pyramid", card.IntroSummary);
        Assert.NotNull(card.ContentBlocks);
        Assert.Equal(5, card.ContentBlocks!.Count);
        Assert.Equal("images/products/introduction/notes.webp", card.ContentBlocks[2].Image);

        var homeCards = await _productService.GetHomeCategoryProductCardsAsync("perfume", take: 8);
        var homeCard = Assert.Single(homeCards);
        Assert.True(homeCard.HasIntroduction);
        Assert.Equal(5, homeCard.ContentBlocks?.Count);

        var categoryPage = await _categoryService.GetCategoryPageDataAsync("perfume", page: 1, pageSize: 24);
        var categoryCard = Assert.Single(categoryPage.Products);
        Assert.True(categoryCard.HasIntroduction);
        Assert.Equal(5, categoryCard.ContentBlocks?.Count);

        // Act 2: Update product replacing 5 blocks with 2 reordered blocks (verifies .AsTracking() deletes removed rows in SQLite!)
        var updateRequest = new UpdateProductRequest
        {
            Name = "Sauvage Parfum",
            Description = "Fallback short description",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "latest",
            CoverImage = "images/products/sauvage.webp",
            Images = new List<string> { "images/products/sauvage.webp" },
            Prices = null, // Preserve existing batches
            ContentBlocks = new List<ProductContentBlockDto>
            {
                new() { Id = "blk-new-2", Type = "paragraph", Text = "Updated second paragraph", SortOrder = 1 },
                new() { Id = "blk-new-1", Type = "title", Text = "Updated Title", SortOrder = 0 }
            }
        };

        await _productService.UpdateProductAsync((int)created.Id, updateRequest);
        _dbContext.ChangeTracker.Clear();

        var dbBlockCountAfterUpdate = await _dbContext.ProductContentBlocks.CountAsync(b => b.ProductId == created.Id);
        Assert.Equal(2, dbBlockCountAfterUpdate);

        var fetchedBlocks = await _productService.GetProductContentBlocksAsync(created.Id);
        Assert.Equal(2, fetchedBlocks.Count);
        Assert.Equal("heading", fetchedBlocks[0].Type);
        Assert.Equal("Updated Title", fetchedBlocks[0].Text);
        Assert.Equal("paragraph", fetchedBlocks[1].Type);
        Assert.Equal("Updated second paragraph", fetchedBlocks[1].Text);

        // Act 3: Dedicated SaveProductContentBlocksAsync clears blocks cleanly
        var cleared = await _productService.SaveProductContentBlocksAsync(created.Id, new List<ProductContentBlockDto>());
        _dbContext.ChangeTracker.Clear();

        Assert.Empty(cleared);
        Assert.Equal(0, await _dbContext.ProductContentBlocks.CountAsync(b => b.ProductId == created.Id));

        var cardAfterClear = Assert.Single((await _productService.GetAllProductCardsAsync()));
        Assert.False(cardAfterClear.HasIntroduction);
        Assert.Null(cardAfterClear.ContentBlocks);
    }

    [Fact]
    public async Task PerfumeScenario_LatestStrategy_ReflectsNewInventoryInputPriceEverywhereWithoutEditingProduct()
    {
        // Arrange: User creates perfume with $10 selling price and pricingStrategy = "latest"
        var (category, brand, supplier, _) = await SeedReferenceDataAsync();

        var perfume = await _productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Noir Signature Perfume",
            Description = "Signature eau de parfum",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "latest",
            CoverImage = "images/products/noir.webp",
            Images = new List<string> { "images/products/noir.webp" },
            Prices = new List<PriceDto>
            {
                new()
                {
                    Amount = 10m,
                    CostPrice = 6m,
                    Currency = "USD",
                    Quantity = 10,
                    EffectiveDate = DateTime.UtcNow.AddMonths(-3)
                }
            },
            ContentBlocks = new List<ProductContentBlockDto>
            {
                new() { Type = "heading", Text = "Signature Notes", SortOrder = 0 },
                new() { Type = "paragraph", Text = "Long-lasting amber and oud accord.", SortOrder = 1 }
            }
        });
        _dbContext.ChangeTracker.Clear();

        // Assert initial $10 across all read paths + basket
        Assert.Equal(10m, (await _productService.GetProductByIdAsync((int)perfume.Id)).Price);
        Assert.Equal(10m, Assert.Single((await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams())).Items).Price);
        Assert.Single(await _productService.SearchProductsByPriceRangeAsync(8m, 12m));
        var initialBasket = await _basketService.AddItemToBasketAsync("shopper-1", perfume.Id, 1);
        Assert.Equal(10m, Assert.Single(initialBasket.Items).UnitPrice);

        // Act: 3 months later, add a new inventory input at $14 (with null Notes & null Currency) WITHOUT editing the product
        var inputResult = await _inventoryService.RegisterInputAsync(new InventoryInputDto
        {
            ProductId = perfume.Id,
            Quantity = 10,
            CostPrice = 9m,
            SalePrice = 14m,
            ReceivedDate = DateTime.UtcNow,
            Notes = null!,
            Currency = null!
        });
        _dbContext.ChangeTracker.Clear();

        // Assert: StockInputDto reports updated display price + inherited currency
        Assert.Equal(14m, inputResult.CurrentProductPrice);
        Assert.Equal("latest", inputResult.PricingStrategy);
        Assert.Equal("USD", inputResult.Currency);

        // Assert: Every customer-facing endpoint now automatically shows $14!
        var detail = await _productService.GetProductByIdAsync((int)perfume.Id);
        Assert.Equal(14m, detail.Price);
        Assert.Equal("latest", detail.PricingStrategy);
        Assert.Equal(2, detail.Prices.Count);

        var pagedCard = Assert.Single((await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams())).Items);
        Assert.Equal(14m, pagedCard.Price);
        Assert.Equal("latest", pagedCard.PricingStrategy);
        Assert.True(pagedCard.HasIntroduction);
        Assert.Equal(2, pagedCard.ContentBlocks?.Count);

        var homeCard = Assert.Single(await _productService.GetHomeCategoryProductCardsAsync("perfume", take: 8));
        Assert.Equal(14m, homeCard.Price);

        Assert.Empty(await _productService.SearchProductsByPriceRangeAsync(8m, 12m));
        var rangeMatches = (await _productService.SearchProductsByPriceRangeAsync(12m, 16m)).ToList();
        Assert.Single(rangeMatches);
        Assert.Equal(14m, rangeMatches[0].Price);

        var updatedBasket = await _basketService.AddItemToBasketAsync("shopper-1", perfume.Id, 1);
        Assert.Equal(14m, Assert.Single(updatedBasket.Items).UnitPrice);

        // Act: Updating product metadata afterwards preserves batches & doesn't hit SQLite FK constraint errors
        await _productService.UpdateProductAsync((int)perfume.Id, new UpdateProductRequest
        {
            Name = "Noir Signature Perfume 100ml",
            Description = "Updated description",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = null, // Should preserve existing "latest"
            Images = new List<string> { "images/products/noir.webp" },
            Prices = null, // Preserve both batches
            ContentBlocks = detail.ContentBlocks
        });
        _dbContext.ChangeTracker.Clear();

        var afterMetadataEdit = await _productService.GetProductByIdAsync((int)perfume.Id);
        Assert.Equal("latest", afterMetadataEdit.PricingStrategy);
        Assert.Equal(14m, afterMetadataEdit.Price);
        Assert.Equal(2, afterMetadataEdit.Prices.Count);

        // Also verify replacing Prices explicitly after inventory input succeeds with SQLite FK enforcement
        await _productService.UpdateProductAsync((int)perfume.Id, new UpdateProductRequest
        {
            Name = "Noir Signature Perfume 100ml",
            Description = "Updated description",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "latest",
            Images = new List<string> { "images/products/noir.webp" },
            Prices = new List<PriceDto>
            {
                new() { Amount = 16m, CostPrice = 10m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow }
            },
            ContentBlocks = detail.ContentBlocks
        });
        _dbContext.ChangeTracker.Clear();

        var afterPriceReplace = await _productService.GetProductByIdAsync((int)perfume.Id);
        Assert.Equal(16m, afterPriceReplace.Price);
        Assert.Single(afterPriceReplace.Prices);
    }

    [Fact]
    public async Task FifoStrategy_ShowsOldestBatchPriceUntilSoldOut_ThenRollsOverToNextBatch()
    {
        // Arrange
        var (category, brand, supplier, customer) = await SeedReferenceDataAsync();

        var perfume = await _productService.AddProductAsync(new CreateProductRequest
        {
            Name = "FIFO Classic Perfume",
            Description = "FIFO test product",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "fifo",
            Prices = new List<PriceDto>
            {
                new()
                {
                    Amount = 10m,
                    CostPrice = 6m,
                    Currency = "USD",
                    Quantity = 3,
                    EffectiveDate = DateTime.UtcNow.AddDays(-30)
                }
            }
        });
        _dbContext.ChangeTracker.Clear();

        await _inventoryService.RegisterInputAsync(new InventoryInputDto
        {
            ProductId = perfume.Id,
            Quantity = 5,
            CostPrice = 9m,
            SalePrice = 14m,
            ReceivedDate = DateTime.UtcNow
        });
        _dbContext.ChangeTracker.Clear();

        // While Batch 1 still has 3 units remaining, FIFO displays $10
        Assert.Equal(10m, (await _productService.GetProductByIdAsync((int)perfume.Id)).Price);
        Assert.Equal(10m, Assert.Single((await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams())).Items).Price);

        // Act: Sell all 3 units of Batch 1 via storefront order
        await _orderService.CreateStorefrontOrderAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "OnlineGateway",
            ShippingAddress = "Tehran, Valiasr St",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = perfume.Id, Quantity = 3, Price = 10m }
            }
        });
        _dbContext.ChangeTracker.Clear();

        // Assert: Batch 1 is exhausted (SoldQuantity == 3), so FIFO automatically rolls over to Batch 2 ($14)
        var batches = await _dbContext.InventoryBatch
            .Where(b => b.ProductId == perfume.Id)
            .OrderBy(b => b.EffectiveDate)
            .ToListAsync();
        Assert.Equal(2, batches.Count);
        Assert.Equal(3, batches[0].SoldQuantity);
        Assert.Equal(0, batches[1].SoldQuantity);

        Assert.Equal(14m, (await _productService.GetProductByIdAsync((int)perfume.Id)).Price);
        Assert.Equal(14m, Assert.Single((await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams())).Items).Price);
        var basket = await _basketService.AddItemToBasketAsync(customer.Id, perfume.Id, 1);
        Assert.Equal(14m, Assert.Single(basket.Items).UnitPrice);
    }

    [Fact]
    public async Task AllPricingStrategiesAndPriceSorting_ResolveCorrectDisplayPrices()
    {
        // Arrange
        var (category, brand, supplier, _) = await SeedReferenceDataAsync();

        var multiBatch = await _productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Multi-Strategy Fragrance",
            Description = "Weighted average test",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "average",
            Prices = new List<PriceDto>
            {
                new() { Amount = 10m, CostPrice = 5m, Currency = "USD", Quantity = 10, EffectiveDate = DateTime.UtcNow.AddDays(-20) },
                new() { Amount = 14m, CostPrice = 8m, Currency = "USD", Quantity = 30, EffectiveDate = DateTime.UtcNow.AddDays(-2) }
            }
        });
        _dbContext.ChangeTracker.Clear();

        // Weighted average = (10*10 + 14*30) / 40 = 520 / 40 = 13.00
        Assert.Equal(13m, (await _productService.GetProductByIdAsync((int)multiBatch.Id)).Price);

        var asFifo = await _productService.UpdatePricingStrategyAsync(multiBatch.Id, "fifo");
        Assert.Equal("fifo", asFifo.PricingStrategy);
        Assert.Equal(10m, asFifo.Price);

        var asLatest = await _productService.UpdatePricingStrategyAsync(multiBatch.Id, "latest_input");
        Assert.Equal("latest", asLatest.PricingStrategy);
        Assert.Equal(14m, asLatest.Price);

        var asLifo = await _productService.UpdatePricingStrategyAsync(multiBatch.Id, "lifo");
        Assert.Equal("lifo", asLifo.PricingStrategy);
        Assert.Equal(14m, asLifo.Price);

        var asHighest = await _productService.UpdatePricingStrategyAsync(multiBatch.Id, "highest");
        Assert.Equal("highest", asHighest.PricingStrategy);
        Assert.Equal(14m, asHighest.Price);

        var asLowest = await _productService.UpdatePricingStrategyAsync(multiBatch.Id, "lowest");
        Assert.Equal("lowest", asLowest.PricingStrategy);
        Assert.Equal(10m, asLowest.Price);

        // Reset to weighted average ($13) and add two sibling products ($10 fifo and $14 latest) to verify SQL sorting
        await _productService.UpdatePricingStrategyAsync(multiBatch.Id, "average");

        var pFifo10 = await _productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Fifo 10",
            Description = "D",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "fifo",
            Prices = new List<PriceDto>
            {
                new() { Amount = 10m, CostPrice = 5m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow.AddDays(-10) },
                new() { Amount = 50m, CostPrice = 30m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow }
            }
        });
        var pLatest14 = await _productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Latest 14",
            Description = "D",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "latest",
            Prices = new List<PriceDto>
            {
                new() { Amount = 5m, CostPrice = 2m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow.AddDays(-10) },
                new() { Amount = 14m, CostPrice = 8m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow }
            }
        });
        _dbContext.ChangeTracker.Clear();

        var asc = await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams { Sort = "price_asc" });
        Assert.Equal(new[] { pFifo10.Id, multiBatch.Id, pLatest14.Id }, asc.Items.Select(x => x.Id).ToArray());

        var desc = await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams { Sort = "price_desc" });
        Assert.Equal(new[] { pLatest14.Id, multiBatch.Id, pFifo10.Id }, desc.Items.Select(x => x.Id).ToArray());
    }

    [Fact]
    public async Task DiscountResolution_RespectsPricingStrategy_WithoutLeakingInactiveBatchDiscount()
    {
        // Arrange
        var (category, brand, supplier, _) = await SeedReferenceDataAsync();

        // Product 1: "latest" strategy. Old batch was discounted (Cost=20, Selling=10), NEW batch is NOT discounted (Cost=10, Selling=14).
        var pNoLongerDiscounted = await _productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Latest Non-Discounted",
            Description = "D",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "latest",
            Prices = new List<PriceDto>
            {
                new() { Amount = 10m, CostPrice = 20m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow.AddDays(-30) },
                new() { Amount = 14m, CostPrice = 10m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow }
            }
        });

        // Product 2: "latest" strategy. Newest batch IS discounted (Cost=20, Selling=14 -> 30% off).
        var pActiveDiscount = await _productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Latest Discounted",
            Description = "D",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "active",
            Availability = "available",
            PricingStrategy = "latest",
            Prices = new List<PriceDto>
            {
                new() { Amount = 18m, CostPrice = 12m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow.AddDays(-30) },
                new() { Amount = 14m, CostPrice = 20m, Currency = "USD", Quantity = 5, EffectiveDate = DateTime.UtcNow }
            }
        });
        _dbContext.ChangeTracker.Clear();

        var cards = (await _productService.GetAllProductCardsAsync()).ToDictionary(c => c.Id);

        Assert.Equal(14m, cards[pNoLongerDiscounted.Id].Price);
        Assert.Null(cards[pNoLongerDiscounted.Id].DiscountPrice);
        Assert.Null(cards[pNoLongerDiscounted.Id].DiscountPercentage);

        Assert.Equal(20m, cards[pActiveDiscount.Id].Price);
        Assert.Equal(14m, cards[pActiveDiscount.Id].DiscountPrice);
        Assert.Equal(30, cards[pActiveDiscount.Id].DiscountPercentage);

        var discountedCarousel = await _productService.GetHomeDiscountedProductCardsAsync(take: 10);
        var onlyDiscounted = Assert.Single(discountedCarousel);
        Assert.Equal(pActiveDiscount.Id, onlyDiscounted.Id);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
