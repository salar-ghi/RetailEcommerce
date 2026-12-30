using System.Net.Sockets;
using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain;
using Domain.Entities;
using Domain.Enums;
using Infrastructure;
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StackExchange.Redis;
using Xunit;

namespace UnitTests;

public class ProductDetailPerformanceAndRedisResilienceTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly Mock<IImageHelper> _imageHelperMock;
    private readonly Mock<IHomeCacheService> _homeCacheMock;

    public ProductDetailPerformanceAndRedisResilienceTests()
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
        _imageHelperMock
            .Setup(h => h.NormalizeMediaPath(It.IsAny<string?>()))
            .Returns<string?>(path => string.IsNullOrWhiteSpace(path) || path.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? null
                : path.TrimStart('/'));
        _imageHelperMock
            .Setup(h => h.GetThumbnailUrl(It.IsAny<string?>()))
            .Returns<string?>(path => string.IsNullOrWhiteSpace(path) ? null : $"{path}.thumb.webp");

        _homeCacheMock = new Mock<IHomeCacheService>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void AddApplicationServices_WhenRedisConnectionEmpty_RegistersDistributedMemoryCache(string? redisConnection)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Server=.;Initial Catalog=Dummy;Trusted_Connection=True;",
            ["ConnectionStrings:RedisConnection"] = redisConnection
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();

        services.AddApplicationServices(configuration);

        using var provider = services.BuildServiceProvider();
        var distributedCache = provider.GetRequiredService<IDistributedCache>();
        Assert.IsType<MemoryDistributedCache>(distributedCache);
    }

    [Fact]
    public void AddApplicationServices_WhenRedisConnectionConfigured_EnforcesSafeTimeoutDefaults()
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Server=.;Initial Catalog=Dummy;Trusted_Connection=True;",
            ["ConnectionStrings:RedisConnection"] = "localhost:6379,abortConnect=true,connectTimeout=30000,syncTimeout=30000,asyncTimeout=30000"
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();

        services.AddApplicationServices(configuration);

        using var provider = services.BuildServiceProvider();
        var redisOptions = provider.GetRequiredService<IOptions<RedisCacheOptions>>().Value;
        Assert.NotNull(redisOptions.ConfigurationOptions);
        Assert.False(redisOptions.ConfigurationOptions!.AbortOnConnectFail);
        Assert.Equal(1500, redisOptions.ConfigurationOptions.ConnectTimeout);
        Assert.Equal(1500, redisOptions.ConfigurationOptions.SyncTimeout);
        Assert.Equal(1500, redisOptions.ConfigurationOptions.AsyncTimeout);
        Assert.Equal(1, redisOptions.ConfigurationOptions.ConnectRetry);
        var endpoint = Assert.IsType<System.Net.IPEndPoint>(Assert.Single(redisOptions.ConfigurationOptions.EndPoints));
        Assert.Equal(System.Net.IPAddress.Loopback, endpoint.Address);
        Assert.Equal(6379, endpoint.Port);
    }

    [Fact]
    public async Task RedisCacheService_OpensCircuitFor30SecondsOnFailure_AndRecoversAfterExpiry()
    {
        var fakeTime = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var cacheMock = new Mock<IDistributedCache>();
        var callCount = 0;

        cacheMock
            .Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, CancellationToken>((_, _) =>
            {
                if (++callCount == 1)
                {
                    throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis down");
                }

                return Task.FromResult<byte[]?>(System.Text.Encoding.UTF8.GetBytes("\"recovered\""));
            });

        var service = new RedisCacheService(cacheMock.Object, NullLogger<RedisCacheService>.Instance, fakeTime);

        // First call fails and trips the 30-second circuit breaker
        var first = await service.GetCachedDataAsync<string>("product:detail:1");
        Assert.Null(first);
        Assert.True(service.IsCircuitOpen);
        Assert.Equal(1, callCount);

        // Subsequent reads/writes/removes during the 30s window fail fast without touching IDistributedCache
        Assert.Null(await service.GetCachedDataAsync<string>("product:detail:1"));
        await service.SetCachedDataAsync("product:detail:1", "val", TimeSpan.FromMinutes(5));
        await service.RemoveCachedDataAsync("product:detail:1");
        Assert.Equal(1, callCount);
        cacheMock.Verify(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()), Times.Never);
        cacheMock.Verify(c => c.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

        // Advance past 30 seconds -> circuit closes and recovers
        fakeTime.Advance(TimeSpan.FromSeconds(30));
        Assert.False(service.IsCircuitOpen);

        var recovered = await service.GetCachedDataAsync<string>("product:detail:1");
        Assert.Equal("recovered", recovered);
        Assert.Equal(2, callCount);
        Assert.False(service.IsCircuitOpen);
    }

    [Fact]
    public async Task RedisCacheService_AlsoTripsCircuitOnTimeoutAndSocketExceptions()
    {
        var timeoutMock = new Mock<IDistributedCache>();
        timeoutMock.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("timed out"));
        var timeoutService = new RedisCacheService(timeoutMock.Object, NullLogger<RedisCacheService>.Instance);
        await timeoutService.GetCachedDataAsync<string>("k1");
        Assert.True(timeoutService.IsCircuitOpen);

        var socketMock = new Mock<IDistributedCache>();
        socketMock.Setup(c => c.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new SocketException((int)SocketError.ConnectionRefused));
        var socketService = new RedisCacheService(socketMock.Object, NullLogger<RedisCacheService>.Instance);
        await socketService.RemoveCachedDataAsync("k2");
        Assert.True(socketService.IsCircuitOpen);
    }

    [Fact]
    public async Task GetProductDetailByIdAsync_UsesLeanStorefrontProjection_ExcludesInternalFieldsAndBase64()
    {
        await SeedRichProductAsync(productId: 42);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisMock = new Mock<IRedisCacheService>();
        var productService = new ProductService(
            _unitOfWork,
            _mapper,
            _imageHelperMock.Object,
            _homeCacheMock.Object,
            redisMock.Object,
            memoryCache);

        var dto = await productService.GetProductDetailByIdAsync(42);

        Assert.Equal(42, dto.Id);
        Assert.Equal("Flagship Serum", dto.Name);
        Assert.Equal("Skin Care", dto.CategoryName);
        Assert.Equal("skin-care", dto.CategorySlug);
        Assert.Equal("DermaLab", dto.BrandName);
        Assert.Equal("uploads/brands/dermalab.webp", dto.BrandLogo);
        Assert.Equal(150_000m, dto.Price);
        Assert.Equal(7, dto.StockQuantity);
        Assert.Equal("available", dto.Availability);
        Assert.True(dto.IsInStock);
        Assert.Equal(4.5m, dto.Rating);
        Assert.Equal(2, dto.ReviewCount);

        // Active non-base64 images only; primary first
        Assert.Equal(new[] { "uploads/products/primary.webp", "uploads/products/side.webp" }, dto.Images);
        Assert.Equal("uploads/products/primary.webp", dto.CoverImage);
        Assert.DoesNotContain(dto.Images, url => url.StartsWith("data:", StringComparison.OrdinalIgnoreCase));

        // Active content blocks only; inline base64 stripped
        Assert.Equal(2, dto.ContentBlocks.Count);
        Assert.Equal("uploads/products/block.webp", dto.ContentBlocks[1].Image);
        Assert.All(dto.ContentBlocks, b => Assert.DoesNotContain("data:", b.Image ?? string.Empty, StringComparison.OrdinalIgnoreCase));

        // Attributes, active variants/options, dimensions, tags
        Assert.Single(dto.Attributes);
        Assert.Equal("volume", dto.Attributes[0].Key);
        Assert.Equal("50 ml", dto.Attributes[0].Value);
        Assert.Single(dto.Variants);
        Assert.Single(dto.Variants[0].Options);
        Assert.Equal("50ml", dto.Variants[0].Options[0].Name);
        Assert.NotNull(dto.Dimensions);
        Assert.Equal(10m, dto.Dimensions.Weight);
        Assert.Equal(new[] { "Hydrating" }, dto.Tags);

        // Internal fields excluded
        Assert.Equal(0, dto.SupplierId);
        Assert.Null(dto.SupplierName);
        Assert.Null(dto.Stock);
        Assert.Null(dto.Location);
        Assert.Empty(dto.Prices);
    }

    [Fact]
    public async Task GetProductDetailByIdAsync_CachesInL1AndL2For5Minutes_AndInvalidatesOnProductStockReviewPricingUpdates()
    {
        await SeedRichProductAsync(productId: 77);

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisStore = new Dictionary<string, ProductDto>();
        var redisMock = new Mock<IRedisCacheService>();
        redisMock
            .Setup(r => r.GetCachedDataAsync<ProductDto>(It.IsAny<string>()))
            .ReturnsAsync((string key) => redisStore.TryGetValue(key, out var val) ? val : null!);
        redisMock
            .Setup(r => r.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<ProductDto>(), It.IsAny<TimeSpan>()))
            .Callback<string, ProductDto, TimeSpan>((key, val, _) => redisStore[key] = val)
            .Returns(Task.CompletedTask);
        redisMock
            .Setup(r => r.RemoveCachedDataAsync(It.IsAny<string>()))
            .Callback<string>(key => redisStore.Remove(key))
            .Returns(Task.CompletedTask);

        var detailKey = ProductStockHelper.GetProductDetailCacheKey(77);
        var productService = new ProductService(_unitOfWork, _mapper, _imageHelperMock.Object, _homeCacheMock.Object, redisMock.Object, memoryCache);
        var stockService = new ProductStockService(_unitOfWork, _mapper, _homeCacheMock.Object, redisMock.Object, memoryCache);
        var reviewService = new ProductReviewService(_unitOfWork, _mapper, _homeCacheMock.Object, redisMock.Object, memoryCache);
        var unitPriceService = new ProductUnitPriceService(_unitOfWork, _mapper, _homeCacheMock.Object, redisMock.Object, memoryCache);

        // 1. Cold load -> populates L1 + L2 with 5-minute TTL
        var first = await productService.GetProductDetailByIdAsync(77);
        Assert.Equal(77, first.Id);
        Assert.True(memoryCache.TryGetValue<ProductDto>(detailKey, out _));
        Assert.True(redisStore.ContainsKey(detailKey));
        redisMock.Verify(r => r.SetCachedDataAsync(detailKey, It.IsAny<ProductDto>(), TimeSpan.FromMinutes(5)), Times.Once);

        // 2. Warm L1 hit -> Redis is not queried again
        await productService.GetProductDetailByIdAsync(77);
        redisMock.Verify(r => r.GetCachedDataAsync<ProductDto>(detailKey), Times.Once);

        // 3. Evict L1 only -> served from L2 Redis and re-warms L1
        memoryCache.Remove(detailKey);
        var fromRedis = await productService.GetProductDetailByIdAsync(77);
        Assert.Equal(77, fromRedis.Id);
        Assert.True(memoryCache.TryGetValue<ProductDto>(detailKey, out _));
        redisMock.Verify(r => r.GetCachedDataAsync<ProductDto>(detailKey), Times.Exactly(2));

        // 4. Stock update invalidates L1 + L2
        await stockService.AddStockAsync(new ProductStockDto { ProductId = 77, Quantity = 3, LowStockThreshold = 1 });
        Assert.False(memoryCache.TryGetValue<ProductDto>(detailKey, out _));
        Assert.False(redisStore.ContainsKey(detailKey));

        // 5. Re-warm and invalidate via review update
        await productService.GetProductDetailByIdAsync(77);
        var existingReview = await _dbContext.ProductReviews.AsNoTracking().FirstAsync(r => r.ProductId == 77 && !r.IsDeleted);
        await reviewService.DeleteReviewAsync((int)existingReview.Id);
        Assert.False(memoryCache.TryGetValue<ProductDto>(detailKey, out _));
        Assert.False(redisStore.ContainsKey(detailKey));

        // 6. Re-warm and invalidate via pricing update (UpdatePricingStrategyAsync + ProductUnitPriceService)
        await productService.GetProductDetailByIdAsync(77);
        await productService.UpdatePricingStrategyAsync(77, "latest");
        Assert.False(memoryCache.TryGetValue<ProductDto>(detailKey, out _));
        Assert.False(redisStore.ContainsKey(detailKey));

        await productService.GetProductDetailByIdAsync(77);
        await unitPriceService.AddUnitPriceAsync(new ProductUnitPriceDto { ProductId = 77, Price = 160_000m });
        Assert.False(memoryCache.TryGetValue<ProductDto>(detailKey, out _));
        Assert.False(redisStore.ContainsKey(detailKey));

        // 7. Re-warm and invalidate via product attribute / content block updates
        await productService.GetProductDetailByIdAsync(77);
        await productService.SaveProductContentBlocksAsync(77, new List<ProductContentBlockDto>
        {
            new() { Type = "paragraph", Text = "Updated block" }
        });
        Assert.False(memoryCache.TryGetValue<ProductDto>(detailKey, out _));
        Assert.False(redisStore.ContainsKey(detailKey));
    }

    private async Task SeedRichProductAsync(long productId)
    {
        var category = new Category { Id = (int)productId, Name = "Skin Care", Description = "Care" };
        var brand = new Brand { Id = (int)productId, Name = "DermaLab", Description = "Lab", ImageUrl = "uploads/brands/dermalab.webp" };
        var supplier = new Supplier { Id = (int)productId, Name = "Secret Supplier", Info = "hidden", Address = "hidden" };
        var space = new StorageSpace { Id = (int)productId, Name = "Secret WH", Code = $"WH-{productId}", Address = "hidden", Description = "hidden", Capacity = 500 };
        var tag = new Tag { Id = (int)productId, Name = "Hydrating" };
        var attrDef = new AttributeDefinition
        {
            Id = (int)productId,
            Code = "volume",
            Name = "Volume",
            DataType = AttributeDataType.Select,
            SortOrder = 1,
            Options = new List<AttributeOption>
            {
                new() { Id = (int)productId * 10 + 1, Label = "50 ml", Value = "50ml", SortOrder = 1 }
            }
        };

        var product = new Product
        {
            Id = productId,
            Name = "Flagship Serum",
            Description = "Hydrating serum",
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            IsActive = true,
            CategoryId = category.Id,
            BrandId = brand.Id,
            StorageLocationNote = "AISLE-9-INTERNAL",
            PricingStrategy = "fifo",
            Dimensions = new ProductDimensions
            {
                Length = 5m,
                Width = 5m,
                Height = 12m,
                Weight = 10m,
                DimensionUnit = "cm",
                WeightUnit = "gram"
            },
            Suppliers = new List<ProductSupplier> { new() { SupplierId = supplier.Id } },
            Tags = new List<ProductTag> { new() { TagId = tag.Id } },
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = $"B-{productId}",
                    CostPrice = 999_999m,
                    SellingPrice = 150_000m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow.AddDays(-2),
                    Quantity = 10,
                    SoldQuantity = 3,
                    Notes = "Internal cost note"
                }
            },
            Stocks = new List<ProductStock>
            {
                new() { Quantity = 7, ReservedQuantity = 0, SpaceId = space.Id, LocationNote = "SECRET-BIN" }
            },
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "uploads/products/side.webp", IsPrimary = false, Description = "side" },
                new() { ImageUrl = "uploads/products/primary.webp", IsPrimary = true, Description = "primary" },
                new() { ImageUrl = "data:image/png;base64,iVBORw0KGgo=", IsPrimary = false, Description = "inline-blob" },
                new() { ImageUrl = "uploads/products/deleted.webp", IsPrimary = false, Description = "deleted", IsDeleted = true }
            },
            ContentBlocks = new List<ProductContentBlock>
            {
                new() { ClientId = "c1", Type = "paragraph", Text = "Overview text", SortOrder = 0 },
                new() { ClientId = "c2", Type = "image", ImageUrl = "uploads/products/block.webp", Caption = "Detail", SortOrder = 1 },
                new() { ClientId = "c3", Type = "image", ImageUrl = "data:image/png;base64,HUGEBLOB", Caption = "Blob", SortOrder = 2, IsDeleted = true }
            },
            AttributeValues = new List<ProductAttributeValue>
            {
                new() { AttributeDefinitionId = attrDef.Id, AttributeOptionId = (int)productId * 10 + 1 }
            },
            VariantDefinitions = new List<ProductVariantDefinition>
            {
                new()
                {
                    Name = "Size",
                    Type = "size",
                    Required = true,
                    DisplayOrder = 1,
                    Options = new List<ProductVariantOption>
                    {
                        new() { DisplayValue = "50ml", ActualValue = "50ml", DisplayOrder = 1, IsAvailable = true },
                        new() { DisplayValue = "100ml", ActualValue = "100ml", DisplayOrder = 2, IsAvailable = false, IsDeleted = true }
                    }
                },
                new()
                {
                    Name = "DeletedVariant",
                    Type = "custom",
                    DisplayOrder = 2,
                    IsDeleted = true
                }
            },
            Reviews = new List<ProductReview>
            {
                new() { UserId = "u1", ReviewerName = "U1", Rating = 5, Comment = "Excellent", IsApproved = true, Status = ProductReviewStatus.Approved },
                new() { UserId = "u2", ReviewerName = "U2", Rating = 4, Comment = "Good", IsApproved = true, Status = ProductReviewStatus.Approved },
                new() { UserId = "u3", ReviewerName = "U3", Rating = 1, Comment = "Removed", IsDeleted = true }
            }
        };

        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Suppliers.Add(supplier);
        _dbContext.StorageSpaces.Add(space);
        _dbContext.Tags.Add(tag);
        _dbContext.AttributeDefinitions.Add(attrDef);
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset initialUtcNow)
        {
            _utcNow = initialUtcNow;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan duration) => _utcNow = _utcNow.Add(duration);
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
