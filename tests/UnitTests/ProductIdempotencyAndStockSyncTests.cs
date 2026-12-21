using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Presentation.Controllers;
using Xunit;

namespace UnitTests;

public class ProductIdempotencyAndStockSyncTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly Mock<IImageHelper> _imageHelperMock;
    private readonly Mock<IHomeCacheService> _homeCacheMock;
    private readonly Mock<IRedisCacheService> _redisCacheMock;

    public ProductIdempotencyAndStockSyncTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);
        _unitOfWork = new UnitOfWork(_dbContext, new Mock<IDistributedCache>().Object);

        var config = new TypeAdapterConfig();
        new ProductMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);

        _imageHelperMock = new Mock<IImageHelper>();

        _homeCacheMock = new Mock<IHomeCacheService>();
        _redisCacheMock = new Mock<IRedisCacheService>();
    }

    [Fact]
    public async Task CreateProduct_WithSameIdempotencyKeyConcurrently_CreatesOnlyOnceAndCachesResult()
    {
        var createCount = 0;
        var nextId = 101;
        var productServiceMock = new Mock<IProductService>();
        productServiceMock
            .Setup(s => s.AddProductAsync(It.IsAny<CreateProductRequest>()))
            .Returns(async () =>
            {
                await Task.Delay(60);
                var id = Interlocked.Increment(ref createCount) == 1 ? 101 : Interlocked.Increment(ref nextId);
                return new ProductDto { Id = id, Name = "Idempotent Item" };
            });
        productServiceMock
            .Setup(s => s.GetProductDetailByIdAsync(It.IsAny<int>()))
            .ReturnsAsync((int id) => new ProductDto { Id = id, Name = "Idempotent Item", IsInStock = true });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        const string key = "req-abc-123";

        var tasks = Enumerable.Range(0, 5)
            .Select(_ =>
            {
                var controller = CreateProductController(productServiceMock.Object, key);
                return controller.CreateProduct(new CreateProductRequest { Name = "Idempotent Item" }, memoryCache);
            })
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, createCount);
        Assert.All(results, actionResult =>
        {
            var created = Assert.IsType<CreatedAtActionResult>(actionResult);
            var dto = Assert.IsType<ProductDto>(created.Value);
            Assert.Equal(101, dto.Id);
        });

        Assert.True(memoryCache.TryGetValue<ProductDto>($"idempotency:product:create:{key}", out var cached));
        Assert.NotNull(cached);
        Assert.Equal(101, cached!.Id);

        // Distinct key creates a new product
        var secondController = CreateProductController(productServiceMock.Object, "req-xyz-999");
        var secondResult = await secondController.CreateProduct(new CreateProductRequest { Name = "Second Item" }, memoryCache);
        var secondCreated = Assert.IsType<CreatedAtActionResult>(secondResult);
        var secondDto = Assert.IsType<ProductDto>(secondCreated.Value);
        Assert.NotEqual(101, secondDto.Id);
        Assert.Equal(2, createCount);
    }

    [Fact]
    public async Task CreateProduct_WhenCreationThrows_DoesNotCacheFailureAndAllowsRetry()
    {
        var attempts = 0;
        var productServiceMock = new Mock<IProductService>();
        productServiceMock
            .Setup(s => s.AddProductAsync(It.IsAny<CreateProductRequest>()))
            .ReturnsAsync(() =>
            {
                if (++attempts == 1)
                {
                    throw new InvalidOperationException("Transient failure");
                }

                return new ProductDto { Id = 202, Name = "Recovered Item" };
            });
        productServiceMock
            .Setup(s => s.GetProductDetailByIdAsync(202))
            .ReturnsAsync(new ProductDto { Id = 202, Name = "Recovered Item" });

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        const string key = "req-retry-01";
        var controller = CreateProductController(productServiceMock.Object, key);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.CreateProduct(new CreateProductRequest { Name = "Recovered Item" }, memoryCache));
        Assert.False(memoryCache.TryGetValue<ProductDto>($"idempotency:product:create:{key}", out _));

        var retryResult = await controller.CreateProduct(new CreateProductRequest { Name = "Recovered Item" }, memoryCache);
        var created = Assert.IsType<CreatedAtActionResult>(retryResult);
        var dto = Assert.IsType<ProductDto>(created.Value);
        Assert.Equal(202, dto.Id);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task AddProductAsync_WhenStockQuantityIsZeroButPricesHaveQuantities_SyncsStocksAndStorageUsage()
    {
        var space = new StorageSpace
        {
            Name = "Main Warehouse",
            Code = "WH-MAIN",
            Address = "Main Street",
            Description = "Primary storage space",
            Capacity = 100,
            Used = 0,
            IsActive = true
        };
        _dbContext.StorageSpaces.Add(space);
        await _dbContext.SaveChangesAsync();

        var productService = new ProductService(
            _unitOfWork,
            _mapper,
            _imageHelperMock.Object,
            _homeCacheMock.Object,
            _redisCacheMock.Object);

        var created = await productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Synced Stock Product",
            Description = "Has positive batches while Stock.Quantity is 0",
            CategoryId = 1,
            BrandId = 1,
            Availability = "available",
            Stock = new StockDto { Quantity = 0, SpaceId = space.Id, ReorderThreshold = 2 },
            Prices = new List<PriceDto>
            {
                new() { BatchNumber = "B1", Amount = 100_000m, CostPrice = 60_000m, Quantity = 7, SoldQuantity = 0 },
                new() { BatchNumber = "B2", Amount = 110_000m, CostPrice = 65_000m, Quantity = 5, SoldQuantity = 0 }
            }
        });

        var dbStocks = await _dbContext.ProductStocks
            .AsNoTracking()
            .Where(s => s.ProductId == created.Id && !s.IsDeleted)
            .ToListAsync();
        var updatedSpace = await _dbContext.StorageSpaces.AsNoTracking().SingleAsync(s => s.Id == space.Id);

        Assert.Equal(2, dbStocks.Count);
        Assert.Equal(12, dbStocks.Sum(s => s.Quantity));
        Assert.Equal(12, updatedSpace.Used);
        Assert.Equal(12, created.StockQuantity);
        Assert.True(created.IsInStock);
    }

    [Fact]
    public async Task StockQuantityAndIsInStock_MatchAcrossProductDtoAndProductCardDto()
    {
        var category = new Category { Id = 1, Name = "General", Description = "General category" };
        var brand = new Brand { Id = 1, Name = "Acme", Description = "Acme brand" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);

        // 1. Stale zero-quantity ProductStock row + active batch (10 - 2 = 8)
        var staleStockProduct = new Product
        {
            Id = 1,
            Name = "Stale Stock Fallback",
            Description = "Desc",
            StorageLocationNote = "",
            CategoryId = 1,
            BrandId = 1,
            IsActive = true,
            Availability = ProductAvailability.Available,
            Stocks = new List<ProductStock> { new() { Quantity = 0, ReservedQuantity = 0 } },
            Batches = new List<ProductInventoryBatch>
            {
                new() { BatchNumber = "S1", Currency = "IRR", PricingTier = "retail", Notes = "", SellingPrice = 50_000m, CostPrice = 30_000m, Quantity = 10, SoldQuantity = 2, EffectiveDate = DateTime.UtcNow }
            }
        };

        // 2. Mixed stock rows (stale 0 + positive 4 with 1 reserved => 3)
        var mixedStockProduct = new Product
        {
            Id = 2,
            Name = "Mixed Stock Rows",
            Description = "Desc",
            StorageLocationNote = "",
            CategoryId = 1,
            BrandId = 1,
            IsActive = true,
            Availability = ProductAvailability.Available,
            Stocks = new List<ProductStock>
            {
                new() { Quantity = 0, ReservedQuantity = 0 },
                new() { Quantity = 4, ReservedQuantity = 1 }
            },
            Batches = new List<ProductInventoryBatch>
            {
                new() { BatchNumber = "M1", Currency = "IRR", PricingTier = "retail", Notes = "", SellingPrice = 50_000m, CostPrice = 30_000m, Quantity = 9, SoldQuantity = 0, EffectiveDate = DateTime.UtcNow }
            }
        };

        // 3. Digital product (no batches, Available) => IsInStock = true
        var digitalProduct = new Product
        {
            Id = 3,
            Name = "Digital License",
            Description = "Desc",
            StorageLocationNote = "",
            CategoryId = 1,
            BrandId = 1,
            IsActive = true,
            Availability = ProductAvailability.Available
        };

        // 4. Sold-out tracked batch (5 - 5 = 0, Available) => IsInStock = false
        var soldOutTracked = new Product
        {
            Id = 4,
            Name = "Sold Out Tracked",
            Description = "Desc",
            StorageLocationNote = "",
            CategoryId = 1,
            BrandId = 1,
            IsActive = true,
            Availability = ProductAvailability.Available,
            Batches = new List<ProductInventoryBatch>
            {
                new() { BatchNumber = "O1", Currency = "IRR", PricingTier = "retail", Notes = "", SellingPrice = 50_000m, CostPrice = 30_000m, Quantity = 5, SoldQuantity = 5, EffectiveDate = DateTime.UtcNow }
            }
        };

        // 5-8. Unavailable / OutOfStock / Discontinued / Draft with positive stock => IsInStock = false
        var unavailableProduct = CreateProductWithStock(5, ProductAvailability.Unavailable);
        var outOfStockProduct = CreateProductWithStock(6, ProductAvailability.OutOfStock);
        var discontinuedProduct = CreateProductWithStock(7, ProductAvailability.Discontinued);
        var draftProduct = CreateProductWithStock(8, ProductAvailability.Draft);

        var allProducts = new[]
        {
            staleStockProduct, mixedStockProduct, digitalProduct, soldOutTracked,
            unavailableProduct, outOfStockProduct, discontinuedProduct, draftProduct
        };
        _dbContext.Products.AddRange(allProducts);
        await _dbContext.SaveChangesAsync();

        var dtos = allProducts.ToDictionary(p => (int)p.Id, p => _mapper.Map<ProductDto>(p));
        var cards = (await ProductCardQueryHelper.ProjectToProductCardsAsync(
            _dbContext.Products.AsNoTracking().OrderBy(p => p.Id),
            _imageHelperMock.Object))
            .ToDictionary(c => c.Id);

        Assert.Equal(8, dtos[1].StockQuantity);
        Assert.Equal(8, cards[1].StockQuantity);
        Assert.True(dtos[1].IsInStock);
        Assert.True(cards[1].IsInStock);

        Assert.Equal(3, dtos[2].StockQuantity);
        Assert.Equal(3, cards[2].StockQuantity);
        Assert.True(dtos[2].IsInStock);
        Assert.True(cards[2].IsInStock);

        Assert.Equal(0, dtos[3].StockQuantity);
        Assert.Equal(0, cards[3].StockQuantity);
        Assert.True(dtos[3].IsInStock);
        Assert.True(cards[3].IsInStock);

        Assert.Equal(0, dtos[4].StockQuantity);
        Assert.Equal(0, cards[4].StockQuantity);
        Assert.False(dtos[4].IsInStock);
        Assert.False(cards[4].IsInStock);

        foreach (var blockedId in new[] { 5, 6, 7, 8 })
        {
            Assert.Equal(5, dtos[blockedId].StockQuantity);
            Assert.Equal(5, cards[blockedId].StockQuantity);
            Assert.False(dtos[blockedId].IsInStock);
            Assert.False(cards[blockedId].IsInStock);
        }
    }

    [Fact]
    public async Task ProductAndStockMutations_InvalidateHomeAndProductDetailCaches()
    {
        var productService = new ProductService(
            _unitOfWork,
            _mapper,
            _imageHelperMock.Object,
            _homeCacheMock.Object,
            _redisCacheMock.Object);
        var inventoryService = new InventoryService(
            _unitOfWork,
            financeService: null,
            _homeCacheMock.Object,
            _redisCacheMock.Object);
        var stockService = new ProductStockService(
            _unitOfWork,
            _mapper,
            _homeCacheMock.Object,
            _redisCacheMock.Object);

        // ProductService.AddProductAsync
        var created = await productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Cached Product",
            Description = "Initial",
            CategoryId = 1,
            BrandId = 1
        });
        VerifyCacheInvalidated(created.Id, times: 1);

        // ProductService.UpdateProductAsync
        await productService.UpdateProductAsync(created.Id, new UpdateProductRequest
        {
            Name = "Cached Product Updated",
            Description = "Updated",
            CategoryId = 1,
            BrandId = 1
        });
        VerifyCacheInvalidated(created.Id, times: 2);

        // InventoryService.RegisterInputAsync / ReserveAsync / ReleaseReservationAsync
        var input = await inventoryService.RegisterInputAsync(new InventoryInputDto
        {
            ProductId = created.Id,
            Quantity = 10,
            CostPrice = 1000m,
            SellingPrice = 2000m
        });
        VerifyCacheInvalidated(created.Id, times: 3);

        await inventoryService.ReserveAsync(input.Id, 2);
        VerifyCacheInvalidated(created.Id, times: 4);

        await inventoryService.ReleaseReservationAsync(input.Id, 1);
        VerifyCacheInvalidated(created.Id, times: 5);

        // ProductStockService.AddStockAsync / UpdateStockAsync / DeleteStockAsync
        var stockDto = new ProductStockDto
        {
            ProductId = created.Id,
            Quantity = 4,
            LowStockThreshold = 1
        };
        await stockService.AddStockAsync(stockDto);
        VerifyCacheInvalidated(created.Id, times: 6);

        var addedStock = await _dbContext.ProductStocks
            .AsNoTracking()
            .FirstAsync(s => s.ProductId == created.Id && s.Quantity == 4);
        await stockService.UpdateStockAsync(new ProductStockDto
        {
            Id = (int)addedStock.Id,
            ProductId = created.Id,
            Quantity = 6,
            LowStockThreshold = 2
        });
        VerifyCacheInvalidated(created.Id, times: 7);

        await stockService.DeleteStockAsync((int)addedStock.Id);
        VerifyCacheInvalidated(created.Id, times: 8);

        // ProductService.DeleteProductAsync
        await productService.DeleteProductAsync(created.Id);
        VerifyCacheInvalidated(created.Id, times: 9);
    }

    private void VerifyCacheInvalidated(long productId, int times)
    {
        _homeCacheMock.Verify(x => x.Invalidate(), Times.Exactly(times));
        _redisCacheMock.Verify(x => x.RemoveCachedDataAsync($"product:{productId}"), Times.Exactly(times));
        _redisCacheMock.Verify(x => x.RemoveCachedDataAsync($"product:detail:{productId}"), Times.Exactly(times));
    }

    private ProductController CreateProductController(IProductService productService, string? idempotencyKey)
    {
        var httpContext = new DefaultHttpContext();
        if (!string.IsNullOrEmpty(idempotencyKey))
        {
            httpContext.Request.Headers["Idempotency-Key"] = idempotencyKey;
        }

        return new ProductController(
            productService: productService,
            attributeService: null!,
            dimensionsService: null!,
            reviewService: null!,
            stockService: null!,
            variantService: null!,
            imageService: null!,
            supplierService: null!,
            tagService: null!,
            unitPriceService: null!,
            imageHelper: _imageHelperMock.Object,
            homeCacheService: _homeCacheMock.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private static Product CreateProductWithStock(long id, ProductAvailability availability)
    {
        return new Product
        {
            Id = id,
            Name = $"Product-{availability}",
            Description = "Desc",
            StorageLocationNote = "",
            CategoryId = 1,
            BrandId = 1,
            IsActive = true,
            Availability = availability,
            Stocks = new List<ProductStock> { new() { Quantity = 5, ReservedQuantity = 0 } },
            Batches = new List<ProductInventoryBatch>
            {
                new() { BatchNumber = $"B-{id}", Currency = "IRR", PricingTier = "retail", Notes = "", SellingPrice = 10_000m, CostPrice = 5_000m, Quantity = 5, SoldQuantity = 0, EffectiveDate = DateTime.UtcNow }
            }
        };
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
