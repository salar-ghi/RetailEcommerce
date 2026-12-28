using System.Security.Claims;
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
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Presentation.Controllers;
using Xunit;

namespace UnitTests;

public class ReviewsCategoryTreeAndShippingTests : IDisposable
{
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

    public ReviewsCategoryTreeAndShippingTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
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
        _mapper = new ServiceMapper(null!, config);

        _imageHelperMock = new Mock<IImageHelper>();
        _imageHelperMock
            .Setup(x => x.NormalizeMediaPath(It.IsAny<string?>()))
            .Returns((string? url) => string.IsNullOrWhiteSpace(url) || url.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? null
                : url.Trim().Replace('\\', '/').TrimStart('/'));
        _imageHelperMock
            .Setup(x => x.GetThumbnailUrl(It.IsAny<string?>()))
            .Returns((string? url) => url);
    }

    [Fact]
    public async Task CustomerReviewWorkflow_EnforcesPendingModeration_VerifiedPurchase_DuplicateGuard_AndStorefrontFiltering()
    {
        var category = new Category { Name = "Perfume", Description = "Fragrance" };
        var brand = new Brand { Name = "Dior", Description = "Luxury" };
        var customer = new User
        {
            Id = "cust-rev-1",
            Username = "sara",
            FirstName = "Sara",
            LastName = "Ahmadi",
            PhoneNumber = "09121112233",
            Email = "sara@example.com",
            PasswordHash = "hash",
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            IsActive = true
        };
        var admin = new User
        {
            Id = "admin-rev-1",
            Username = "admin",
            FirstName = "Site",
            LastName = "Admin",
            PhoneNumber = "09120000001",
            Email = "admin@example.com",
            PasswordHash = "hash",
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            IsActive = true
        };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Users.AddRange(customer, admin);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "Sauvage",
            Description = "EDP",
            StorageLocationNote = string.Empty,
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = "B1",
                    SellingPrice = 500_000m,
                    CostPrice = 400_000m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow,
                    Quantity = 5,
                    Notes = string.Empty
                }
            }
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();

        // Seed a paid order containing product so IsVerifiedPurchase is detected automatically.
        _dbContext.Orders.Add(new Order
        {
            Id = "ord-rev-1",
            CustomerId = customer.Id,
            Status = OrderStatus.Delivered,
            PaymentDate = DateTime.UtcNow,
            Notes = string.Empty,
            Items = new List<OrderItem>
            {
                new() { ProductId = product.Id, Quantity = 1, UnitPrice = 500_000m, DiscountedPrice = 500_000m }
            }
        });
        await _dbContext.SaveChangesAsync();

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var homeCache = new Mock<IHomeCacheService>();
        var productService = new ProductService(_unitOfWork, _mapper, _imageHelperMock.Object, homeCache.Object, null, memoryCache);
        var reviewService = new ProductReviewService(_unitOfWork, _mapper, homeCache.Object, null, memoryCache);

        var controller = new ProductController(
            productService,
            null!, null!, reviewService, null!, null!, null!, null!, null!, null!,
            _imageHelperMock.Object,
            homeCache.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, customer.Id),
                        new Claim(ClaimTypes.Name, "IgnoredClaimName")
                    }, "test"))
                }
            }
        };

        // 1. Customer submits review -> 201 Created, Pending, IsApproved = false, IsVerifiedPurchase = true
        var createRes = await controller.SubmitCustomerReviewForProduct(product.Id, new CreateProductReviewRequest
        {
            Rating = 5,
            Title = "Great scent",
            Comment = "Long lasting fragrance and fast delivery."
        });
        var created = Assert.IsType<ObjectResult>(createRes);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);

        var savedReview = await _dbContext.ProductReviews.AsNoTracking().SingleAsync();
        Assert.Equal(ProductReviewStatus.Pending, savedReview.Status);
        Assert.False(savedReview.IsApproved);
        Assert.True(savedReview.IsVerifiedPurchase);
        Assert.Equal("Sara Ahmadi", savedReview.ReviewerName);
        Assert.Equal(customer.Id, savedReview.UserId);

        // 2. Updating own pending review updates instead of duplicating
        var updatePendingRes = await controller.SubmitCustomerReviewForProduct(product.Id, new CreateProductReviewRequest
        {
            Rating = 4,
            Title = "Updated title",
            Comment = "Still great fragrance after a week of use."
        });
        Assert.Equal(StatusCodes.Status201Created, Assert.IsType<ObjectResult>(updatePendingRes).StatusCode);
        Assert.Single(await _dbContext.ProductReviews.AsNoTracking().ToListAsync());

        // 3. Public storefront GET returns ZERO reviews and product detail shows 0 rating / 0 count
        var publicBefore = Assert.IsType<ProductReviewListResponseDto>(
            Assert.IsType<OkObjectResult>(await controller.GetApprovedProductReviews(product.Id)).Value);
        Assert.Equal(0, publicBefore.TotalApprovedCount);
        Assert.Empty(publicBefore.Items);
        Assert.Equal(0m, publicBefore.AverageRating);

        var detailBefore = await productService.GetProductDetailByIdAsync((int)product.Id);
        Assert.Equal(0m, detailBefore.Rating);
        Assert.Equal(0, detailBefore.ReviewCount);

        // 4. Admin lists pending queue -> sees 1 pending item
        var adminQueue = Assert.IsType<AdminProductReviewPagedResultDto>(
            Assert.IsType<OkObjectResult>(await controller.GetAdminReviews(status: "Pending")).Value);
        Assert.Equal(1, adminQueue.PendingCount);
        var pendingItem = Assert.Single(adminQueue.Items);
        Assert.Equal("Sauvage", pendingItem.ProductName);

        // 5. Admin approves review with reply -> invalidates caches & becomes publicly visible
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, admin.Id),
                    new Claim(ClaimTypes.Role, "Admin")
                }, "test"))
            }
        };

        var modOk = Assert.IsType<OkObjectResult>(await controller.ModerateReview(savedReview.Id, new ModerateReviewRequest
        {
            Status = "Approved",
            AdminReply = "Thank you for your feedback!"
        }));
        var moderatedDto = Assert.IsType<ProductReviewDto>(modOk.Value);
        Assert.True(moderatedDto.IsApproved);
        Assert.Equal(ProductReviewStatus.Approved, moderatedDto.Status);
        Assert.Equal(admin.Id, moderatedDto.ModeratedByUserId);
        Assert.NotNull(moderatedDto.ModeratedAtUtc);
        homeCache.Verify(x => x.Invalidate(), Times.AtLeastOnce);

        // 6. Public storefront GET now exposes approved review with distribution & averageRating
        var publicAfter = Assert.IsType<ProductReviewListResponseDto>(
            Assert.IsType<OkObjectResult>(await controller.GetApprovedProductReviews(product.Id)).Value);
        Assert.Equal(1, publicAfter.TotalApprovedCount);
        Assert.Equal(4m, publicAfter.AverageRating);
        Assert.Equal(1, publicAfter.RatingDistribution[4]);
        Assert.Equal("Thank you for your feedback!", Assert.Single(publicAfter.Items).AdminReply);

        var detailAfter = await productService.GetProductDetailByIdAsync((int)product.Id);
        Assert.Equal(4m, detailAfter.Rating);
        Assert.Equal(1, detailAfter.ReviewCount);

        // 7. Duplicate approved review from same customer returns 409 Conflict
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, customer.Id)
                }, "test"))
            }
        };
        var conflictRes = await controller.SubmitCustomerReviewForProduct(product.Id, new CreateProductReviewRequest
        {
            Rating = 5,
            Comment = "Trying to post a second approved review."
        });
        Assert.IsType<ConflictObjectResult>(conflictRes);
    }

    [Fact]
    public async Task CategoryTree_ComputesRecursiveCounts_AndEmptyCategoriesReturn200WithoutErrors()
    {
        var brand = new Brand { Name = "BrandX", Description = "Desc" };
        var root = new Category { Name = "الکترونیک", Description = "Electronics" };
        _dbContext.Brands.Add(brand);
        _dbContext.Categories.Add(root);
        await _dbContext.SaveChangesAsync();

        var phones = new Category { Name = "موبایل", Description = "Phones", ParentId = root.Id };
        var emptySub = new Category { Name = "لوازم خالی", Description = "Empty sub", ParentId = root.Id };
        _dbContext.Categories.AddRange(phones, emptySub);
        await _dbContext.SaveChangesAsync();

        var gamingPhones = new Category { Name = "گوشی گیمینگ", Description = "Gaming phones", ParentId = phones.Id };
        _dbContext.Categories.Add(gamingPhones);
        await _dbContext.SaveChangesAsync();

        _dbContext.Products.AddRange(
            new Product { Name = "P1", Description = "D", StorageLocationNote = string.Empty, CategoryId = root.Id, BrandId = brand.Id, IsActive = true, Status = ProductStatus.Active, Availability = ProductAvailability.Available },
            new Product { Name = "P2", Description = "D", StorageLocationNote = string.Empty, CategoryId = phones.Id, BrandId = brand.Id, IsActive = true, Status = ProductStatus.Active, Availability = ProductAvailability.Available },
            new Product { Name = "P3", Description = "D", StorageLocationNote = string.Empty, CategoryId = gamingPhones.Id, BrandId = brand.Id, IsActive = true, Status = ProductStatus.Active, Availability = ProductAvailability.Available },
            new Product { Name = "Inactive", Description = "D", StorageLocationNote = string.Empty, CategoryId = emptySub.Id, BrandId = brand.Id, IsActive = false, Status = ProductStatus.Inactive, Availability = ProductAvailability.Unavailable }
        );
        await _dbContext.SaveChangesAsync();

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var categoryService = new CategoryService(
            _unitOfWork,
            new Mock<ICurrentUserService>().Object,
            _mapper,
            _imageHelperMock.Object,
            memoryCache: memoryCache);

        var controller = new CategoryController(
            categoryService,
            new CategoryAttributeService(_unitOfWork, _mapper, memoryCache),
            _imageHelperMock.Object,
            new Mock<IHomeCacheService>().Object);

        // 1. Tree returns recursive counts
        var treeResult = await controller.GetCategoryTree();
        var tree = Assert.IsAssignableFrom<IReadOnlyList<CategoryTreeNodeDto>>(
            Assert.IsType<OkObjectResult>(treeResult.Result).Value);
        var rootNode = Assert.Single(tree);
        Assert.Equal(1, rootNode.DirectProductCount);
        Assert.Equal(3, rootNode.TotalProductCount);

        var phonesNode = rootNode.Children.Single(c => c.Id == phones.Id);
        Assert.Equal(1, phonesNode.DirectProductCount);
        Assert.Equal(2, phonesNode.TotalProductCount);

        var emptyNode = rootNode.Children.Single(c => c.Id == emptySub.Id);
        Assert.Equal(0, emptyNode.DirectProductCount);
        Assert.Equal(0, emptyNode.TotalProductCount);

        // 2. Resolving parent by numeric ID includes all descendant products
        var parentById = Assert.IsType<CategoryPageDataDto>(
            Assert.IsType<OkObjectResult>((await controller.GetCategoryIndex(root.Id.ToString())).Result).Value);
        Assert.Equal(3, parentById.TotalCount);
        Assert.Equal("الکترونیک", parentById.CategoryName);
        Assert.Equal(2, parentById.SubCategories.Count);

        // 3. Empty subcategory returns 200 OK with empty Products and populated ParentCategory
        var emptySubPage = Assert.IsType<CategoryPageDataDto>(
            Assert.IsType<OkObjectResult>((await controller.GetCategoryIndex("لوازم-خالی")).Result).Value);
        Assert.Equal(0, emptySubPage.TotalCount);
        Assert.Empty(emptySubPage.Products);
        Assert.Equal("لوازم خالی", emptySubPage.CategoryName);
        Assert.NotNull(emptySubPage.ParentCategory);
        Assert.Equal(root.Id, emptySubPage.ParentCategory!.Id);

        // 4. Unknown slug also safely returns 200 OK with empty Products
        var unknownPage = Assert.IsType<CategoryPageDataDto>(
            Assert.IsType<OkObjectResult>((await controller.GetCategoryIndex("non-existent-sub")).Result).Value);
        Assert.Equal(0, unknownPage.TotalCount);
        Assert.Empty(unknownPage.Products);
    }

    [Fact]
    public void ShippingCalculator_AppliesStandardTipaxAndFreeThresholdInCanonicalIrr()
    {
        // Standard / Post / پست: 220,000 Toman = 2,200,000 IRR below 15,000,000 Toman (150,000,000 IRR)
        Assert.Equal(2_200_000m, ShippingCalculator.CalculateShippingAmount("standard", netSubtotalIrr: 5_000_000m));
        Assert.Equal(2_200_000m, ShippingCalculator.CalculateShippingAmount("post", netSubtotalIrr: 149_999_999m));
        Assert.Equal(2_200_000m, ShippingCalculator.CalculateShippingAmount("پست", netSubtotalIrr: 100_000_000m));
        Assert.False(ShippingCalculator.IsFreightCollect("standard"));
        Assert.False(ShippingCalculator.IsFreightCollect("post"));
        Assert.False(ShippingCalculator.IsFreightCollect("پست"));
        Assert.False(ShippingCalculator.IsFreightCollect(null));

        // Tipax / تیپاکس: Freight Collect (پس‌کرایه) => 0 IRR added to online total regardless of subtotal
        Assert.True(ShippingCalculator.IsFreightCollect("tipax"));
        Assert.True(ShippingCalculator.IsFreightCollect("تیپاکس"));
        Assert.Equal(0m, ShippingCalculator.CalculateShippingAmount("tipax", netSubtotalIrr: 5_000_000m));
        Assert.Equal(0m, ShippingCalculator.CalculateShippingAmount("تیپاکس", netSubtotalIrr: 50_000_000m));
        Assert.Equal(0m, ShippingCalculator.CalculateShippingAmount("tipax", netSubtotalIrr: 160_000_000m));

        // Free shipping at or above 15,000,000 Toman = 150,000,000 IRR
        Assert.Equal(0m, ShippingCalculator.CalculateShippingAmount("standard", netSubtotalIrr: 150_000_000m));
        Assert.Equal(0m, ShippingCalculator.CalculateShippingAmount(null, netSubtotalIrr: 150_000_000m, fallbackRequestedShippingAmountIrr: 2_200_000m, enforceFreeThresholdWithoutMethod: true));

        // Manual fallback preserved when method omitted and below threshold
        Assert.Equal(46_000m, ShippingCalculator.CalculateShippingAmount(null, netSubtotalIrr: 900_000m, fallbackRequestedShippingAmountIrr: 46_000m, enforceFreeThresholdWithoutMethod: false));
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
