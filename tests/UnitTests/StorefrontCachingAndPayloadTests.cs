using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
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
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Presentation.Controllers;
using Presentation.Helpers;
using Xunit;

namespace UnitTests;

public class StorefrontCachingAndPayloadTests : IDisposable
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly Mock<IImageHelper> _imageHelperMock;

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

    private sealed class RecordingMemoryCache : IMemoryCache
    {
        private readonly Dictionary<object, (object? Value, MemoryCacheEntryOptions? Options)> _entries = new();
        public TimeSpan? LastAbsoluteExpirationRelativeToNow { get; private set; }

        public ICacheEntry CreateEntry(object key) => new RecordingCacheEntry(this, key);

        public void Dispose() { }

        public void Remove(object key) => _entries.Remove(key);

        public bool TryGetValue(object key, out object? value)
        {
            if (_entries.TryGetValue(key, out var entry))
            {
                value = entry.Value;
                return true;
            }

            value = null;
            return false;
        }

        private sealed class RecordingCacheEntry : ICacheEntry
        {
            private readonly RecordingMemoryCache _owner;
            private bool _disposed;

            public RecordingCacheEntry(RecordingMemoryCache owner, object key)
            {
                _owner = owner;
                Key = key;
            }

            public object Key { get; }
            public object? Value { get; set; }
            public DateTimeOffset? AbsoluteExpiration { get; set; }
            public TimeSpan? AbsoluteExpirationRelativeToNow { get; set; }
            public TimeSpan? SlidingExpiration { get; set; }
            public IList<Microsoft.Extensions.Primitives.IChangeToken> ExpirationTokens { get; } = new List<Microsoft.Extensions.Primitives.IChangeToken>();
            public IList<PostEvictionCallbackRegistration> PostEvictionCallbacks { get; } = new List<PostEvictionCallbackRegistration>();
            public CacheItemPriority Priority { get; set; }
            public long? Size { get; set; }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _owner.LastAbsoluteExpirationRelativeToNow = AbsoluteExpirationRelativeToNow;
                _owner._entries[Key] = (Value, null);
            }
        }
    }

    public StorefrontCachingAndPayloadTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(new DbQueryTimingInterceptor())
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        _dbContext = new SqliteTestAppDbContext(options);
        _dbContext.Database.EnsureCreated();
        _unitOfWork = new UnitOfWork(_dbContext, new Mock<IDistributedCache>().Object);

        var config = new TypeAdapterConfig();
        new ProductMappingProfile().Register(config);
        new CategoryMappingProfile().Register(config);
        new BrandMappingProfile().Register(config);
        new BannerMappingProfile().Register(config);
        new OrderMappingProfile().Register(config);
        new PaymentMappingProfile().Register(config);
        new UserMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);

        _imageHelperMock = new Mock<IImageHelper>();
        _imageHelperMock
            .Setup(x => x.NormalizeMediaPath(It.IsAny<string?>()))
            .Returns((string? url) => string.IsNullOrWhiteSpace(url) || url.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? null
                : url.Trim().Replace('\\', '/').TrimStart('/'));
        _imageHelperMock
            .Setup(x => x.GetThumbnailUrl(It.IsAny<string?>()))
            .Returns((string? url) => string.IsNullOrWhiteSpace(url)
                ? null
                : url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) && !url.EndsWith("_thumb.webp", StringComparison.OrdinalIgnoreCase)
                    ? url[..^5] + "_thumb.webp"
                    : url);
    }

    [Fact]
    public void HomeCacheService_DefaultL1Ttl_IsFiveMinutes()
    {
        var recordingCache = new RecordingMemoryCache();
        var cacheService = new HomeCacheService(recordingCache);

        cacheService.Set("desktop", new { ok = true });

        Assert.Equal(TimeSpan.FromMinutes(5), recordingCache.LastAbsoluteExpirationRelativeToNow);
        Assert.Equal(TimeSpan.FromMinutes(2), HomeCacheService.SoftFreshWindow);
        Assert.Equal(TimeSpan.FromMinutes(15), HomeCacheService.DefaultL2Ttl);
    }

    [Fact]
    public async Task HomeController_Index_OmitsEmptyCarousels_NullBase64_ContentBlocks_AndSupportsETag304()
    {
        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var homeCache = new HomeCacheService(memoryCache);

        var bannerService = new Mock<IBannerService>();
        bannerService
            .Setup(x => x.GetByPlacementAsync(BannerPageCode.HOME_TOP))
            .ReturnsAsync(new List<BannerDto>
            {
                new()
                {
                    Id = 1,
                    Name = "Hero",
                    Description = "Top Banner",
                    Link = "/offers",
                    ImageUrl = "images/banners/hero.webp",
                    MobileImageUrl = "images/banners/hero_m.webp",
                    Placements = new List<PlacementDto>()
                }
            });
        bannerService
            .Setup(x => x.GetByPlacementAsync(BannerPageCode.HOME_BOTTOM))
            .ReturnsAsync(new List<BannerDto>());

        var productService = new Mock<IProductService>();
        productService
            .Setup(x => x.GetHomeCategoryProductCardsSlimAsync("کالای دیجیتال", It.IsAny<int>(), It.IsAny<bool>()))
            .ReturnsAsync(new List<ProductCardDto>
            {
                new()
                {
                    Id = 42,
                    Name = "Laptop",
                    CoverImage = "images/products/laptop_thumb.webp",
                    HasIntroduction = true,
                    IntroSummary = "Lightweight laptop",
                    ContentBlocks = new List<ProductContentBlockDto>
                    {
                        new() { Id = "b1", Type = "paragraph", Text = "Should be stripped" }
                    }
                }
            });
        productService
            .Setup(x => x.GetHomeCategoryProductCardsSlimAsync("موبایل", It.IsAny<int>(), It.IsAny<bool>()))
            .ReturnsAsync(Array.Empty<ProductCardDto>());
        productService
            .Setup(x => x.GetHomeDiscountedProductCardsSlimAsync(It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<ProductCardDto>());
        productService
            .Setup(x => x.GetHomeCategoryProductCardsSlimAsync("عطر و ادکلن", It.IsAny<int>(), It.IsAny<bool>()))
            .ReturnsAsync(Array.Empty<ProductCardDto>());
        productService
            .Setup(x => x.GetHomeNewestProductCardsSlimAsync(It.IsAny<int>()))
            .ReturnsAsync(Array.Empty<ProductCardDto>());

        var services = new ServiceCollection();
        services.AddSingleton(bannerService.Object);
        services.AddSingleton(productService.Object);
        services.AddSingleton(_imageHelperMock.Object);
        using var provider = services.BuildServiceProvider();

        var homeService = new HomeService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            _imageHelperMock.Object,
            homeCache);

        var firstContext = new DefaultHttpContext();
        firstContext.Response.Body = new MemoryStream();
        var controller = new HomeController(homeService, homeCache)
        {
            ControllerContext = new ControllerContext { HttpContext = firstContext }
        };

        var firstResult = await controller.Index("desktop");
        Assert.IsType<EmptyResult>(firstResult);
        Assert.Equal(StatusCodes.Status200OK, firstContext.Response.StatusCode);
        Assert.Equal("application/json; charset=utf-8", firstContext.Response.ContentType);
        Assert.Equal("Accept-Encoding", firstContext.Response.Headers.Vary.ToString());
        Assert.Equal("public, max-age=60, stale-while-revalidate=300", controller.Response.Headers.CacheControl.ToString());
        var etag = controller.Response.Headers.ETag.ToString();
        Assert.False(string.IsNullOrWhiteSpace(etag));

        firstContext.Response.Body.Position = 0;
        var json = new StreamReader(firstContext.Response.Body).ReadToEnd();
        var model = JsonSerializer.Deserialize<HomeIndexDto>(json, WebJsonOptions);
        Assert.NotNull(model);

        Assert.Single(model!.ProductCarousels);
        var card = Assert.Single(model.ProductCarousels[0].Products);
        Assert.Null(card.ContentBlocks);
        Assert.True(card.HasIntroduction);
        Assert.Equal("Lightweight laptop", card.IntroSummary);
        Assert.Equal("images/products/laptop_thumb.webp", card.CoverImage);
        Assert.Equal("images/products/laptop_thumb.webp", card.ThumbnailUrl);

        Assert.DoesNotContain("imageBase64", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mobileImageBase64", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contentBlocks", json, StringComparison.OrdinalIgnoreCase);

        // Conditional request with exact, weak, comma-separated, and wildcard If-None-Match hits cache and returns 304.
        foreach (var headerValue in new[] { etag, $"W/{etag}", $"\"other\", {etag}", "*" })
        {
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            controller.Request.Headers.IfNoneMatch = headerValue;

            var notModified = await controller.Index("desktop");
            var status = Assert.IsType<StatusCodeResult>(notModified);
            Assert.Equal(StatusCodes.Status304NotModified, status.StatusCode);
            Assert.Equal("public, max-age=60, stale-while-revalidate=300", controller.Response.Headers.CacheControl.ToString());
            Assert.Equal(etag, controller.Response.Headers.ETag.ToString());
            Assert.Equal("Accept-Encoding", controller.Response.Headers.Vary.ToString());
        }

        // Mismatch returns 200 OK from cache.
        var mismatchContext = new DefaultHttpContext();
        mismatchContext.Response.Body = new MemoryStream();
        controller.ControllerContext = new ControllerContext { HttpContext = mismatchContext };
        controller.Request.Headers.IfNoneMatch = "\"stale-etag\"";
        var mismatchResult = await controller.Index("desktop");
        Assert.IsType<EmptyResult>(mismatchResult);
        Assert.Equal(StatusCodes.Status200OK, mismatchContext.Response.StatusCode);
        Assert.True(mismatchContext.Response.Body.Length > 0);

        bannerService.Verify(x => x.GetByPlacementAsync(BannerPageCode.HOME_TOP), Times.Once);
    }

    [Fact]
    public async Task ProductService_And_ProductController_SlimLists_Thumbnails_And_DigitalStock_WorkEndToEnd()
    {
        var category = new Category { Name = "Digital", Description = "Digital goods" };
        var brand = new Brand { Name = "Bazar", Description = "Store brand", ImageUrl = "images/brands/bazar.webp" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var trackedProduct = new Product
        {
            Name = "Wireless Mouse",
            Description = "Fallback mouse description",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            PricingStrategy = ProductPricingCalculator.StrategyFifo,
            StorageLocationNote = string.Empty,
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "images/products/mouse-side.webp", Description = "Mouse side view", IsPrimary = false },
                new() { ImageUrl = "images/products/mouse-main.webp", Description = "Mouse front view", IsPrimary = true },
                new() { ImageUrl = "data:image/png;base64,AAA=", Description = "Ignored inline blob", IsPrimary = false }
            },
            ContentBlocks = new List<ProductContentBlock>
            {
                new() { ClientId = "h1", Type = "heading", Text = "Overview", SortOrder = 0 },
                new() { ClientId = "p1", Type = "paragraph", Text = "Ergonomic 2.4GHz wireless mouse with quiet clicks.", SortOrder = 1 }
            },
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = "B1",
                    SellingPrice = 150000m,
                    CostPrice = 180000m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow.AddDays(-2),
                    Quantity = 10,
                    SoldQuantity = 0,
                    Notes = string.Empty
                }
            }
        };

        var digitalProduct = new Product
        {
            Name = "Gift Card E-Code",
            Description = "Instant digital voucher delivered electronically.",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            PricingStrategy = ProductPricingCalculator.StrategyFifo,
            StorageLocationNote = string.Empty,
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "images/products/giftcard.webp", IsPrimary = true }
            }
        };

        _dbContext.Products.AddRange(trackedProduct, digitalProduct);
        await _dbContext.SaveChangesAsync();

        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var productService = new ProductService(
            _unitOfWork,
            _mapper,
            _imageHelperMock.Object,
            new HomeCacheService(memoryCache),
            cacheService: null,
            memoryCache: memoryCache);

        var controller = new ProductController(
            productService,
            null!, null!, null!, null!, null!, null!, null!, null!, null!,
            _imageHelperMock.Object,
            new HomeCacheService(memoryCache))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // Unpaged slim list
        var listResult = await controller.GetAllProducts(null);
        var listOk = Assert.IsType<OkObjectResult>(listResult);
        var cards = Assert.IsAssignableFrom<IReadOnlyList<ProductCardDto>>(listOk.Value);
        Assert.Equal(2, cards.Count);

        var mouseCard = cards.Single(c => c.Id == (int)trackedProduct.Id);
        Assert.Null(mouseCard.ContentBlocks);
        Assert.True(mouseCard.HasIntroduction);
        Assert.Equal("Ergonomic 2.4GHz wireless mouse with quiet clicks.", mouseCard.IntroSummary);
        Assert.Equal("images/products/mouse-main_thumb.webp", mouseCard.CoverImage);
        Assert.Equal("images/products/mouse-main_thumb.webp", mouseCard.ThumbnailUrl);
        Assert.True(mouseCard.IsInStock);

        var digitalCard = cards.Single(c => c.Id == (int)digitalProduct.Id);
        Assert.Equal(0, digitalCard.StockQuantity);
        Assert.True(digitalCard.IsInStock);
        Assert.Equal("Instant digital voucher delivered electronically.", digitalCard.IntroSummary);
        Assert.False(digitalCard.HasIntroduction);

        // Paged slim list
        var pagedResult = await controller.GetAllProducts(new ProductCatalogQueryParams { Page = 1, PageSize = 10 });
        var pagedOk = Assert.IsType<OkObjectResult>(pagedResult);
        var paged = Assert.IsType<ProductCatalogPagedResultDto>(pagedOk.Value);
        Assert.All(paged.Items, item =>
        {
            Assert.Null(item.ContentBlocks);
            Assert.NotNull(item.ThumbnailUrl);
            Assert.Equal(item.CoverImage, item.ThumbnailUrl);
        });

        // PDP detail with Cache-Control, ETag, 304, backward-compatible images[], and imageThumbnails[]
        var detailResult = await controller.GetProductDetailById((int)trackedProduct.Id);
        var detailOk = Assert.IsType<OkObjectResult>(detailResult);
        var detail = Assert.IsType<ProductDto>(detailOk.Value);
        Assert.Equal("public, max-age=30, stale-while-revalidate=60", controller.Response.Headers.CacheControl.ToString());
        var etag = controller.Response.Headers.ETag.ToString();
        Assert.False(string.IsNullOrWhiteSpace(etag));

        Assert.Equal(new[] { "images/products/mouse-main.webp", "images/products/mouse-side.webp" }, detail.Images);
        Assert.Equal(2, detail.ImageThumbnails.Count);
        Assert.Equal("images/products/mouse-main.webp", detail.ImageThumbnails[0].Url);
        Assert.Equal("images/products/mouse-main_thumb.webp", detail.ImageThumbnails[0].ThumbnailUrl);
        Assert.Equal("Mouse front view", detail.ImageThumbnails[0].AltText);
        Assert.True(detail.ImageThumbnails[0].IsPrimary);
        Assert.Equal("images/products/mouse-side_thumb.webp", detail.ImageThumbnails[1].ThumbnailUrl);
        Assert.Equal("Mouse side view", detail.ImageThumbnails[1].AltText);
        Assert.False(detail.ImageThumbnails[1].IsPrimary);
        Assert.DoesNotContain(detail.ImageThumbnails, img => img.Url.StartsWith("data:", StringComparison.OrdinalIgnoreCase));

        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        controller.Request.Headers.IfNoneMatch = etag;
        var detail304 = await controller.GetProductDetailById((int)trackedProduct.Id);
        Assert.Equal(StatusCodes.Status304NotModified, Assert.IsType<StatusCodeResult>(detail304).StatusCode);

        // Digital product detail reports IsInStock = true despite zero tracked stock
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var digitalDetailOk = Assert.IsType<OkObjectResult>(await controller.GetProductDetailById((int)digitalProduct.Id));
        var digitalDetail = Assert.IsType<ProductDto>(digitalDetailOk.Value);
        Assert.Equal(0, digitalDetail.StockQuantity);
        Assert.True(digitalDetail.IsInStock);
    }

    [Fact]
    public async Task BasketController_HasPrivateNoStore_AndMergeGuestBasketIsTransactionalAndIdempotent()
    {
        var attr = Attribute.GetCustomAttribute(typeof(BasketController), typeof(PrivateNoStoreAttribute)) as PrivateNoStoreAttribute;
        Assert.NotNull(attr);

        var httpContext = new DefaultHttpContext();
        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        var resultExecutingContext = new ResultExecutingContext(
            actionContext,
            new List<IFilterMetadata>(),
            new OkResult(),
            controller: new object());
        attr!.OnResultExecuting(resultExecutingContext);
        Assert.Equal("private, no-store", httpContext.Response.Headers.CacheControl.ToString());

        var category = new Category { Name = "Cat", Description = "Desc" };
        var brand = new Brand { Name = "Brand", Description = "Desc" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "Phone",
            Description = "Smart phone",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty,
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = "B-PHONE",
                    SellingPrice = 1000m,
                    CostPrice = 900m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow,
                    Quantity = 5,
                    SoldQuantity = 0,
                    Notes = string.Empty
                }
            }
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();

        var redisCache = new Mock<IRedisCacheService>();
        redisCache.Setup(x => x.GetCachedDataAsync<BasketDto>(It.IsAny<string>())).ReturnsAsync((BasketDto)null!);

        var basketService = new BasketService(_unitOfWork, redisCache.Object);
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns("user-123");

        var controller = new BasketController(basketService, currentUser.Object, _imageHelperMock.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "user-123") }, "test"))
                }
            }
        };

        await basketService.AddItemToBasketAsync("guest-abc", product.Id, 2);
        await basketService.AddItemToBasketAsync("user-123", product.Id, 1);

        var firstMergeAction = await controller.MergeBasket(new MergeBasketRequest
        {
            GuestId = "guest-abc",
            UserId = "user-123"
        });
        var firstMerged = Assert.IsType<BasketDto>(Assert.IsType<OkObjectResult>(firstMergeAction.Result).Value);
        Assert.Equal(3, firstMerged.TotalItems);
        Assert.Equal(3000m, firstMerged.TotalPrice);

        // Retrying the exact same merge must not duplicate quantities.
        var secondMergeAction = await controller.MergeBasket(new MergeBasketRequest
        {
            GuestId = "guest-abc",
            UserId = "user-123"
        });
        var secondMerged = Assert.IsType<BasketDto>(Assert.IsType<OkObjectResult>(secondMergeAction.Result).Value);
        Assert.Equal(3, secondMerged.TotalItems);
        Assert.Equal(3000m, secondMerged.TotalPrice);

        var guestAfterMerge = await _unitOfWork.Baskets.GetByOwnerIdWithItemsAsync("guest-abc");
        Assert.Null(guestAfterMerge);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
