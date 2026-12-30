using Application.Common;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Mapping;
using Application.Services;
using Domain;
using Domain.Entities;
using Domain.Enums;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;

namespace UnitTests;

public class ProductCardAndPaginationTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly Mock<IImageHelper> _mockImageHelper;
    private readonly ProductService _productService;
    private readonly CategoryService _categoryService;

    public ProductCardAndPaginationTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);

        var mockCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockCache.Object);

        var config = new TypeAdapterConfig();
        new ProductMappingProfile().Register(config);
        new CategoryMappingProfile().Register(config);
        new BrandMappingProfile().Register(config);
        _mapper = new ServiceMapper(null!, config);

        _mockImageHelper = new Mock<IImageHelper>();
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

        var mockCurrentUser = new Mock<ICurrentUserService>();
        var categoryAttributeService = new CategoryAttributeService(_unitOfWork, _mapper);

        _productService = new ProductService(_unitOfWork, _mapper, _mockImageHelper.Object);
        _categoryService = new CategoryService(_unitOfWork, mockCurrentUser.Object, _mapper, _mockImageHelper.Object, null, categoryAttributeService);
    }

    [Fact]
    public async Task GetProductCardsPagedAsync_SupportsPaginationSlugCategorySearchAndAllSorts()
    {
        // Arrange
        var brandDior = new Brand { Id = 1, Name = "Dior", Description = "Luxury" };
        var brandSamsung = new Brand { Id = 2, Name = "Samsung", Description = "Tech" };
        _dbContext.Brands.AddRange(brandDior, brandSamsung);

        var perfumeRoot = new Category { Id = 1, Name = "عطر و ادکلن", Description = "Perfume" };
        var perfumeMen = new Category { Id = 2, Name = "عطر مردانه", Description = "Men Perfume", ParentId = 1 };
        var mobileRoot = new Category { Id = 3, Name = "موبایل", Description = "Mobile" };
        _dbContext.Categories.AddRange(perfumeRoot, perfumeMen, mobileRoot);

        var now = DateTime.UtcNow;

        var p1 = CreateProduct(1, "Sauvage Elixir", 2, 1, 500m, 400m, 10, now.AddDays(-1), "images/products/p1.webp", new[] { 5, 5 });
        var p2 = CreateProduct(2, "Homme Intense", 2, 1, 200m, 200m, 5, now.AddDays(-5), "images/products/p2.webp", new[] { 3, 4 });
        var p3 = CreateProduct(3, "Fahrenheit", 1, 1, 900m, 900m, 8, now.AddDays(-30), "images/products/p3.webp", new[] { 4 });
        var p4 = CreateProduct(4, "Galaxy S25", 3, 2, 1500m, 1200m, 20, now.AddDays(-2), "images/products/p4.webp", new[] { 5 });

        _dbContext.Products.AddRange(p1, p2, p3, p4);
        await _dbContext.SaveChangesAsync();

        // Act 1: filter by English slug "perfume" + paginate
        var perfumePage1 = await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams
        {
            CategorySlug = "perfume",
            Page = 1,
            PageSize = 2,
            Sort = "newest"
        });

        Assert.Equal(3, perfumePage1.TotalCount);
        Assert.Equal(2, perfumePage1.TotalPages);
        Assert.Equal(2, perfumePage1.Items.Count);
        Assert.Equal(1, perfumePage1.Items[0].Id);
        Assert.Equal("images/products/p1_thumb.webp", perfumePage1.Items[0].CoverImage);
        Assert.Equal("Dior", perfumePage1.Items[0].BrandName);
        Assert.Equal(500m, perfumePage1.Items[0].Price);
        Assert.Equal(400m, perfumePage1.Items[0].DiscountPrice);
        Assert.Equal(20, perfumePage1.Items[0].DiscountPercentage);
        Assert.Equal(5m, perfumePage1.Items[0].Rating);
        Assert.Equal(2, perfumePage1.Items[0].ReviewCount);
        Assert.Equal(10, perfumePage1.Items[0].StockQuantity);
        Assert.Equal("available", perfumePage1.Items[0].Availability);
        Assert.True(perfumePage1.Items[0].IsNew);
        Assert.Null(perfumePage1.Items[0].FilterSpecs);

        // Act 2: price_asc sort
        var priceAsc = await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams
        {
            CategorySlug = "perfume",
            Sort = "price_asc"
        });
        Assert.Equal(new[] { 2, 1, 3 }, priceAsc.Items.Select(x => x.Id).ToArray());

        // Act 3: price_desc sort
        var priceDesc = await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams
        {
            CategorySlug = "perfume",
            Sort = "price_desc"
        });
        Assert.Equal(new[] { 3, 1, 2 }, priceDesc.Items.Select(x => x.Id).ToArray());

        // Act 4: rating sort
        var byRating = await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams
        {
            CategorySlug = "perfume",
            Sort = "rating"
        });
        Assert.Equal(new[] { 1, 3, 2 }, byRating.Items.Select(x => x.Id).ToArray());

        // Act 5: search filter + categoryId
        var searched = await _productService.GetProductCardsPagedAsync(new ProductCatalogQueryParams
        {
            CategoryId = 1,
            Search = "sauvage"
        });
        Assert.Single(searched.Items);
        Assert.Equal(1, searched.Items[0].Id);
    }

    [Fact]
    public async Task GetCategoryPageDataAsync_ResolvesStorefrontSlugsAndAttachesOnlyFilterableSpecs()
    {
        // Arrange: Persian category tree matching DatabaseSeeder + Beauty & Skincare
        var brand = new Brand { Id = 1, Name = "Apple", Description = "Tech" };
        _dbContext.Brands.Add(brand);

        _dbContext.Categories.AddRange(
            new Category { Id = 10, Name = "کالای دیجیتال", Description = "Electronics" },
            new Category { Id = 11, Name = "موبایل", Description = "Mobile", ParentId = 10 },
            new Category { Id = 12, Name = "کامپیوتر و لپ‌تاپ", Description = "Laptop", ParentId = 10 },
            new Category { Id = 13, Name = "عطر و ادکلن", Description = "Perfume" },
            new Category { Id = 14, Name = "آرایشی و بهداشتی", Description = "Beauty" },
            new Category { Id = 15, Name = "مراقبت از پوست", Description = "Skincare", ParentId = 14 });

        var filterableDef = new AttributeDefinition
        {
            Id = 1,
            Code = "ram",
            Name = "RAM",
            DataType = AttributeDataType.String,
            IsFilterable = true
        };
        var nonFilterableDef = new AttributeDefinition
        {
            Id = 2,
            Code = "internal_notes",
            Name = "Internal Notes",
            DataType = AttributeDataType.String,
            IsFilterable = false
        };
        _dbContext.AttributeDefinitions.AddRange(filterableDef, nonFilterableDef);

        var laptop = CreateProduct(100, "MacBook Pro", 12, 1, 2000m, 2000m, 4, DateTime.UtcNow, "images/products/macbook.webp");
        laptop.AttributeValues.Add(new ProductAttributeValue
        {
            AttributeDefinitionId = 1,
            StringValue = "16GB"
        });
        laptop.AttributeValues.Add(new ProductAttributeValue
        {
            AttributeDefinitionId = 2,
            StringValue = "Warehouse internal note"
        });

        var skincareItem = CreateProduct(101, "Vitamin C Serum", 15, 1, 50m, 40m, 12, DateTime.UtcNow, "images/products/serum.webp");
        _dbContext.Products.AddRange(laptop, skincareItem);
        await _dbContext.SaveChangesAsync();

        // Act
        var electronicsPage = await _categoryService.GetCategoryPageDataAsync("Electronics", page: 1, pageSize: 24);
        var laptopPage = await _categoryService.GetCategoryPageDataAsync("Laptop", page: 1, pageSize: 24);
        var beautyPage = await _categoryService.GetCategoryPageDataAsync("Beauty", page: 1, pageSize: 24);
        var skincarePage = await _categoryService.GetCategoryPageDataAsync("Skincare", page: 1, pageSize: 24);

        // Assert
        Assert.Equal("کالای دیجیتال", electronicsPage.Category?.Name);
        Assert.Equal(1, electronicsPage.TotalCount);
        Assert.Single(electronicsPage.Products);

        Assert.Equal("کامپیوتر و لپ‌تاپ", laptopPage.Category?.Name);
        Assert.Single(laptopPage.Products);
        var laptopCard = laptopPage.Products[0];
        Assert.Equal("images/products/macbook_thumb.webp", laptopCard.CoverImage);
        Assert.NotNull(laptopCard.FilterSpecs);
        Assert.Single(laptopCard.FilterSpecs!);
        Assert.Equal("ram", laptopCard.FilterSpecs![0].Code);
        Assert.Equal("16GB", laptopCard.FilterSpecs[0].Value);

        Assert.Equal("آرایشی و بهداشتی", beautyPage.Category?.Name);
        Assert.Single(beautyPage.Products);

        Assert.Equal("مراقبت از پوست", skincarePage.Category?.Name);
        Assert.Single(skincarePage.Products);
        Assert.Equal(20, skincarePage.Products[0].DiscountPercentage);
    }

    [Fact]
    public void AppDbContextModel_ContainsAllRequiredPerformanceIndexes()
    {
        var model = _dbContext.GetService<IDesignTimeModel>().Model;

        // Products(CategoryId, Status, CreatedTime DESC) and Products(BrandId)
        var productEntity = model.FindEntityType(typeof(Product))!;
        var productCompositeIndex = productEntity.GetIndexes().FirstOrDefault(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "CategoryId", "Status", "CreatedTime" }));
        Assert.NotNull(productCompositeIndex);
        Assert.Equal(new[] { false, false, true }, productCompositeIndex!.IsDescending);
        Assert.Contains(productEntity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "BrandId" }));

        // ProductImages(ProductId, IsPrimary)
        var imageEntity = model.FindEntityType(typeof(ProductImage))!;
        Assert.Contains(imageEntity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProductId", "IsPrimary" }));

        // ProductAttributes(ProductId) and ProductAttributeValues(ProductId)
        var attrEntity = model.FindEntityType(typeof(ProductAttribute))!;
        Assert.Contains(attrEntity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProductId" }));

        var attrValEntity = model.FindEntityType(typeof(ProductAttributeValue))!;
        Assert.Contains(attrValEntity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProductId" }));

        // ProductReviews(ProductId)
        var reviewEntity = model.FindEntityType(typeof(ProductReview))!;
        Assert.Contains(reviewEntity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "ProductId" }));

        // Banners(IsActive, Priority)
        var bannerEntity = model.FindEntityType(typeof(Banner))!;
        Assert.Contains(bannerEntity.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { "IsActive", "Priority" }));

        // Orders(CustomerId, CreatedTime DESC)
        var orderEntity = model.FindEntityType(typeof(Order))!;
        var orderIndex = orderEntity.GetIndexes().FirstOrDefault(i =>
            i.Properties.Select(p => p.Name).SequenceEqual(new[] { "CustomerId", "CreatedTime" }));
        Assert.NotNull(orderIndex);
        Assert.Equal(new[] { false, true }, orderIndex!.IsDescending);
    }

    [Fact]
    public async Task HomeAndSearchCardEndpoints_ReturnSlimCardsWithThumbnailsAndPagination()
    {
        var brand = new Brand { Id = 1, Name = "Sony", Description = "Tech" };
        _dbContext.Brands.Add(brand);

        var digitalRoot = new Category { Id = 20, Name = "کالای دیجیتال", Description = "Digital" };
        var mobileSub = new Category { Id = 21, Name = "موبایل", Description = "Mobile", ParentId = 20 };
        _dbContext.Categories.AddRange(digitalRoot, mobileSub);

        var now = DateTime.UtcNow;
        _dbContext.Products.AddRange(
            CreateProduct(201, "Xperia 1 VI", 21, 1, 1000m, 800m, 7, now.AddDays(-1), "images/products/xperia.webp", new[] { 5 }),
            CreateProduct(202, "Alpha A7 IV", 20, 1, 2500m, 2500m, 3, now.AddDays(-3), "images/products/alpha.webp", new[] { 4, 5 }),
            CreateProduct(203, "WH-1000XM5", 20, 1, 400m, 300m, 15, now.AddDays(-2), "images/products/xm5.webp", new[] { 5, 4 }));
        await _dbContext.SaveChangesAsync();

        var allCards = await _productService.GetAllProductCardsAsync();
        Assert.Equal(3, allCards.Count);
        Assert.All(allCards, c => Assert.EndsWith("_thumb.webp", c.CoverImage));

        var homeMobile = await _productService.GetHomeCategoryProductCardsAsync("موبایل", take: 10, orderByNewest: true);
        Assert.Single(homeMobile);
        Assert.Equal(201, homeMobile[0].Id);
        Assert.True(homeMobile[0].IsNew);

        var homeDiscounted = await _productService.GetHomeDiscountedProductCardsAsync(take: 10);
        Assert.Equal(2, homeDiscounted.Count);
        Assert.Equal(203, homeDiscounted[0].Id); // 25% discount > 20% discount
        Assert.Equal(25, homeDiscounted[0].DiscountPercentage);

        var byName = await _productService.SearchProductsByNameAsync("alpha", page: 1, pageSize: 10);
        Assert.Single(byName);
        Assert.Equal(202, byName[0].Id);

        var byPrice = await _productService.SearchProductsByPriceRangeAsync(250m, 900m, page: 1, pageSize: 10);
        Assert.Equal(2, byPrice.Count);

        var byCategory = await _productService.SearchProductsByCategoryAsync(20, page: 1, pageSize: 2);
        Assert.Equal(2, byCategory.Count);
    }

    private static Product CreateProduct(
        long id,
        string name,
        int categoryId,
        int brandId,
        decimal costPrice,
        decimal sellingPrice,
        int stockQty,
        DateTime createdTime,
        string imageUrl,
        int[]? reviewRatings = null)
    {
        var product = new Product
        {
            Id = id,
            Name = name,
            Description = new string('D', 1000),
            CategoryId = categoryId,
            BrandId = brandId,
            IsActive = true,
            IsDeleted = false,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            CreatedTime = createdTime,
            StorageLocationNote = string.Empty,
            Images = new List<ProductImage>
            {
                new() { ImageUrl = imageUrl, IsPrimary = true, Description = string.Empty },
                new() { ImageUrl = imageUrl.Replace(".webp", "_secondary.webp"), IsPrimary = false, Description = string.Empty }
            },
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = $"B-{id}",
                    CostPrice = costPrice,
                    SellingPrice = sellingPrice,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = createdTime,
                    Quantity = stockQty,
                    SoldQuantity = 0,
                    Notes = string.Empty
                }
            },
            Stocks = new List<ProductStock>
            {
                new() { Quantity = stockQty, ReservedQuantity = 0 }
            }
        };

        if (reviewRatings != null)
        {
            foreach (var rating in reviewRatings)
            {
                product.Reviews.Add(new ProductReview
                {
                    UserId = "user-1",
                    ReviewerName = "User 1",
                    Rating = rating,
                    Comment = "Great product",
                    IsApproved = true,
                    Status = ProductReviewStatus.Approved
                });
            }
        }

        return product;
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
