using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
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
using Infrastructure.Diagnostics;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Presentation.Controllers;
using Presentation.Helpers;
using Presentation.Models;
using Xunit;

namespace UnitTests;

public class LockoutBasketWarrantyGlobalSearchTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SqliteTestAppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly Mock<IImageHelper> _imageHelperMock;
    private readonly Mock<ICurrentUserService> _currentUserMock;
    private readonly PasswordHasher _passwordHasher;
    private readonly IOptions<JwtSettings> _jwtOptions;
    private readonly JwtTokenGenerator _jwtTokenGenerator;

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
                        property.ValueGenerated = ValueGenerated.Never;
                        property.SetDefaultValueSql("X'01'");
                    }
                }
            }
        }
    }

    public LockoutBasketWarrantyGlobalSearchTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _currentUserMock = new Mock<ICurrentUserService>();
        _currentUserMock.SetupGet(x => x.UserId).Returns("actor-test");
        _currentUserMock.SetupGet(x => x.Claims).Returns(Array.Empty<Claim>());

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(new AuditInterceptor(_currentUserMock.Object))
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

        _passwordHasher = new PasswordHasher();
        _jwtOptions = Options.Create(new JwtSettings
        {
            Key = "SuperSecretKeyForTestingAdminLockoutAndGlobalSearch123!",
            Issuer = "TestIssuer",
            Audience = "TestAudience",
            ExpirationMinutes = 60,
            RefreshTokenExpirationDays = 30
        });
        _jwtTokenGenerator = new JwtTokenGenerator(_jwtOptions);
    }

    [Fact]
    public async Task AdminLogin_SupportsUsernameEmailPersianArabicDigitsAndIsAdminWithoutRoles_EndToEnd()
    {
        var superAdminRole = new Role { Name = "SuperAdmin", CreatedBy = "seed", ModifiedBy = "seed" };
        _dbContext.Roles.Add(superAdminRole);
        await _dbContext.SaveChangesAsync();

        var isAdminOnlyUser = new User
        {
            Id = "admin-no-role",
            Username = "salar.admin",
            Email = "salar.admin@example.com",
            PhoneNumber = "09108592503",
            FirstName = "Salar",
            LastName = "Admin",
            PasswordHash = _passwordHasher.HashPassword("StrongPass123!"),
            IsActive = true,
            IsAdmin = true,
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty
        };

        var superAdminUser = new User
        {
            Id = "super-admin-user",
            Username = "super.op",
            Email = "super@example.com",
            PhoneNumber = "09123334455",
            FirstName = "Super",
            LastName = "Op",
            PasswordHash = _passwordHasher.HashPassword("StrongPass123!"),
            IsActive = true,
            IsAdmin = false,
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            UserRoles = new List<UserRole>
            {
                new() { UserId = "super-admin-user", RoleId = superAdminRole.Id, CreatedBy = "seed", ModifiedBy = "seed" }
            }
        };

        _dbContext.Users.AddRange(isAdminOnlyUser, superAdminUser);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var userService = new UserService(_unitOfWork, _mapper, _passwordHasher, _currentUserMock.Object, _jwtTokenGenerator, _jwtOptions);
        var authController = new AuthController(userService, _jwtTokenGenerator, _jwtOptions)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // 1. Login by non-phone username + IsAdmin=true without UserRole rows -> 200 OK & JWT carries ClaimTypes.Role="Admin"
        var byUsername = Assert.IsType<OkObjectResult>(
            await authController.AdminLogin(new LoginDto { PhoneNumber = "  salar.admin ", Password = "StrongPass123!" }));
        var usernameEnv = Assert.IsType<ApiResponse<object>>(byUsername.Value);
        var jwtProp = usernameEnv.Data!.GetType().GetProperty("Token")!.GetValue(usernameEnv.Data)!.ToString()!;
        var token = new JwtSecurityTokenHandler().ReadJwtToken(jwtProp);
        Assert.Contains(token.Claims, c => (c.Type == ClaimTypes.Role || c.Type == "role") && c.Value == "Admin");

        // 2. Login by Persian digits (۰۹۱۰۸۵۹۲۵۰۳)
        authController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var byPersianDigits = Assert.IsType<OkObjectResult>(
            await authController.AdminLogin(new LoginDto { PhoneNumber = " ۰۹۱۰۸۵۹۲۵۰۳ ", Password = "StrongPass123!" }));
        Assert.Equal(StatusCodes.Status200OK, byPersianDigits.StatusCode);

        // 3. Login by Arabic-Indic digits (٠٩١٠٨٥٩٢٥٠٣)
        authController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var byArabicDigits = Assert.IsType<OkObjectResult>(
            await authController.AdminLogin(new LoginDto { PhoneNumber = "٠٩١٠٨٥٩٢٥٠٣", Password = "StrongPass123!" }));
        Assert.Equal(StatusCodes.Status200OK, byArabicDigits.StatusCode);

        // 4. Login by Email
        authController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var byEmail = Assert.IsType<OkObjectResult>(
            await authController.AdminLogin(new LoginDto { PhoneNumber = "salar.admin@example.com", Password = "StrongPass123!" }));
        Assert.Equal(StatusCodes.Status200OK, byEmail.StatusCode);

        // 5. Login with SuperAdmin role via Username property on LoginDto
        authController.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        var bySuperAdmin = Assert.IsType<OkObjectResult>(
            await authController.AdminLogin(new LoginDto { Username = "super.op", Password = "StrongPass123!" }));
        Assert.Equal(StatusCodes.Status200OK, bySuperAdmin.StatusCode);
    }

    [Fact]
    public async Task Basket_SoftDeletedReactivation_FilteredIndexes_AndDomainValidations_Prevent503()
    {
        var category = new Category { Name = "Electronics", Description = "Tech" };
        var brand = new Brand { Name = "Apple", Description = "Apple" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var activeProduct = new Product
        {
            Name = "iPhone 16 Pro",
            Description = "Phone",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty,
            Batches = new List<ProductInventoryBatch>
            {
                new() { BatchNumber = "B1", SellingPrice = 50_000_000m, CostPrice = 45_000_000m, Currency = "IRR", PricingTier = "retail", EffectiveDate = DateTime.UtcNow, Quantity = 5, Notes = string.Empty }
            },
            Stocks = new List<ProductStock>
            {
                new() { Quantity = 5, ReservedQuantity = 0, RowVersion = new byte[] { 1 } }
            }
        };
        var inactiveProduct = new Product
        {
            Name = "Disabled Product",
            Description = "Inactive",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = false,
            Status = ProductStatus.Inactive,
            Availability = ProductAvailability.Unavailable,
            StorageLocationNote = string.Empty
        };
        var outOfStockProduct = new Product
        {
            Name = "Empty Stock Product",
            Description = "Empty",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.OutOfStock,
            StorageLocationNote = string.Empty,
            Stocks = new List<ProductStock>
            {
                new() { Quantity = 0, ReservedQuantity = 0, RowVersion = new byte[] { 1 } }
            }
        };

        _dbContext.Products.AddRange(activeProduct, inactiveProduct, outOfStockProduct);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var redisMock = new Mock<IRedisCacheService>();
        var basketService = new BasketService(_unitOfWork, redisMock.Object);
        const string ownerId = "user-softdelete-basket";

        // 1. Add item -> ClearBasketAsync (AuditInterceptor soft-deletes Basket + BasketItems!) -> re-add same item
        await basketService.AddItemToBasketAsync(ownerId, activeProduct.Id, 2);
        await basketService.ClearBasketAsync(ownerId);
        _dbContext.ChangeTracker.Clear();

        var softDeletedBasket = await _dbContext.Baskets.IgnoreQueryFilters().FirstOrDefaultAsync(b => b.OwnerId == ownerId);
        Assert.NotNull(softDeletedBasket);
        Assert.True(softDeletedBasket!.IsDeleted);

        // Re-adding after ClearBasketAsync reactivates existing Basket & BasketItem cleanly without SQL 2601 Duplicate Key
        var reactivatedAfterClear = await basketService.AddItemToBasketAsync(ownerId, activeProduct.Id, 1);
        Assert.Single(reactivatedAfterClear.Items);
        Assert.Equal(1, reactivatedAfterClear.Items[0].Quantity);
        Assert.Equal(1, reactivatedAfterClear.TotalItems);

        // 2. RemoveItemFromBasketAsync (AuditInterceptor soft-deletes BasketItem!) -> re-add same product reactivates BasketItem
        await basketService.RemoveItemFromBasketAsync(ownerId, activeProduct.Id);
        _dbContext.ChangeTracker.Clear();

        var deletedItem = await _dbContext.BasketItems.FirstOrDefaultAsync(i => i.ProductId == activeProduct.Id);
        Assert.NotNull(deletedItem);
        Assert.True(deletedItem!.IsDeleted);

        var reactivatedItem = await basketService.AddItemToBasketAsync(ownerId, activeProduct.Id, 3);
        Assert.Single(reactivatedItem.Items);
        Assert.Equal(3, reactivatedItem.Items[0].Quantity);

        // 3. MergeGuestBasketAsync into a previously soft-deleted user basket succeeds cleanly
        await basketService.ClearBasketAsync(ownerId);
        await basketService.AddItemToBasketAsync("guest-reactivate", activeProduct.Id, 2);
        var merged = await basketService.MergeGuestBasketAsync("guest-reactivate", ownerId);
        Assert.Single(merged.Items);
        Assert.Equal(2, merged.Items[0].Quantity);

        // 4. Domain validation returns KeyNotFoundException (404) or InvalidOperationException (409) cleanly
        await Assert.ThrowsAsync<KeyNotFoundException>(() => basketService.AddItemToBasketAsync(ownerId, 999999L, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => basketService.AddItemToBasketAsync(ownerId, inactiveProduct.Id, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => basketService.AddItemToBasketAsync(ownerId, outOfStockProduct.Id, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => basketService.AddItemToBasketAsync(ownerId, activeProduct.Id, 10));

        // 5. Verify SQL Server model uses filtered unique indexes [IsDeleted] = 0 on Baskets & BasketItems
        var sqlOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=localhost;Database=BasketIndexCheck;Trusted_Connection=True;")
            .Options;
        using var sqlDb = new AppDbContext(sqlOptions);
        var model = sqlDb.GetService<IDesignTimeModel>().Model;

        var basketIdx = model.FindEntityType(typeof(Basket))!
            .GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name).SequenceEqual(["OwnerId"]));
        Assert.True(basketIdx.IsUnique);
        Assert.Equal("[IsDeleted] = 0", basketIdx.GetFilter());

        var basketItemIdx = model.FindEntityType(typeof(BasketItem))!
            .GetIndexes()
            .Single(i => i.Properties.Select(p => p.Name).SequenceEqual(["BasketId", "ProductId"]));
        Assert.True(basketItemIdx.IsUnique);
        Assert.Equal("[IsDeleted] = 0", basketItemIdx.GetFilter());
    }

    [Theory]
    [InlineData("داریا همراه", 18, "گارانتی 18 ماهه داریا همراه")]
    [InlineData("شرکتی", 12, "گارانتی 12 ماهه شرکتی")]
    [InlineData("گارانتی داریا همراه", 18, "گارانتی 18 ماهه داریا همراه")]
    [InlineData("گارانتی ۱۸ ماهه داریا همراه", 18, "گارانتی ۱۸ ماهه داریا همراه")]
    [InlineData("گارانتی 24 ماهه اصلی", 24, "گارانتی 24 ماهه اصلی")]
    [InlineData("گارانتی شرکتی", null, "گارانتی شرکتی")]
    [InlineData("گارانتی شرکتی", 0, "گارانتی شرکتی")]
    [InlineData(null, 24, "گارانتی 24 ماهه")]
    [InlineData("  ", 0, null)]
    [InlineData(null, null, null)]
    public void ProductWarrantyHelper_BuildsExpectedWarrantyLabel(string? name, int? months, string? expected)
    {
        Assert.Equal(expected, ProductWarrantyHelper.BuildWarrantyLabel(name, months));
    }

    [Fact]
    public async Task ProductWarranty_FlowsAcrossCreateUpdateDetailCardsAndHomeIndex()
    {
        var category = new Category { Name = "موبایل", Description = "Phones" };
        var brand = new Brand { Name = "Samsung", Description = "Tech" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var homeCache = new HomeCacheService(memoryCache);
        var productService = new ProductService(_unitOfWork, _mapper, _imageHelperMock.Object, homeCache, null, memoryCache);

        var created = await productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Galaxy S25 Ultra",
            Description = "Flagship",
            CategoryId = category.Id,
            BrandId = brand.Id,
            Status = "active",
            Availability = "available",
            WarrantyName = "داریا همراه",
            WarrantyDurationMonths = 18,
            Images = new List<string> { "images/products/s25.webp" },
            Prices = new List<PriceDto>
            {
                new() { Amount = 900_000_000m, CostPrice = 950_000_000m, Quantity = 4 }
            }
        });

        Assert.Equal("داریا همراه", created.WarrantyName);
        Assert.Equal(18, created.WarrantyDurationMonths);
        Assert.Equal("گارانتی 18 ماهه داریا همراه", created.WarrantyLabel);

        var detail = await productService.GetProductDetailByIdAsync(created.Id);
        Assert.Equal("داریا همراه", detail.WarrantyName);
        Assert.Equal(18, detail.WarrantyDurationMonths);
        Assert.Equal("گارانتی 18 ماهه داریا همراه", detail.WarrantyLabel);

        var adminDetail = await productService.GetProductAdminDetailByIdAsync(created.Id);
        Assert.Equal("گارانتی 18 ماهه داریا همراه", adminDetail.WarrantyLabel);

        var cards = await productService.GetAllProductCardsSlimAsync();
        var card = Assert.Single(cards);
        Assert.Equal("داریا همراه", card.WarrantyName);
        Assert.Equal(18, card.WarrantyDurationMonths);
        Assert.Equal("گارانتی 18 ماهه داریا همراه", card.WarrantyLabel);

        var updated = await productService.UpdateProductAsync(created.Id, new UpdateProductRequest
        {
            Name = "Galaxy S25 Ultra",
            Description = "Flagship",
            CategoryId = category.Id,
            BrandId = brand.Id,
            Status = "active",
            Availability = "available",
            WarrantyName = "شرکتی",
            WarrantyDurationMonths = 24,
            Images = new List<string> { "images/products/s25.webp" }
        });

        Assert.Equal("شرکتی", updated.WarrantyName);
        Assert.Equal(24, updated.WarrantyDurationMonths);
        Assert.Equal("گارانتی 24 ماهه شرکتی", updated.WarrantyLabel);

        // Verify HomeService includes warranty on HomeIndexDto cards
        var bannerService = new Mock<IBannerService>();
        bannerService.Setup(b => b.GetByPlacementAsync(It.IsAny<BannerPageCode>())).ReturnsAsync(Array.Empty<BannerDto>());
        var services = new ServiceCollection();
        services.AddSingleton(bannerService.Object);
        services.AddSingleton<IProductService>(productService);
        services.AddSingleton(_imageHelperMock.Object);
        services.AddScoped(_ => new CategoryService(_unitOfWork, _currentUserMock.Object, _mapper, _imageHelperMock.Object));
        using var sp = services.BuildServiceProvider();

        var homeService = new HomeService(sp.GetRequiredService<IServiceScopeFactory>(), _imageHelperMock.Object, homeCache);
        var home = await homeService.BuildHomeIndexAsync("desktop");
        var homeCard = home.ProductCarousels.SelectMany(c => c.Products).First(p => p.Id == created.Id);
        Assert.Equal("شرکتی", homeCard.WarrantyName);
        Assert.Equal(24, homeCard.WarrantyDurationMonths);
        Assert.Equal("گارانتی 24 ماهه شرکتی", homeCard.WarrantyLabel);
    }

    [Fact]
    public async Task StorefrontOrderCheckout_WithTipax_ChargesZeroOnlineShippingAndMarksFreightCollect()
    {
        var category = new Category { Name = "Digital", Description = "Tech" };
        var brand = new Brand { Name = "Brand", Description = "B" };
        var customer = new User
        {
            Id = "ship-user-1",
            Username = "shipuser",
            PhoneNumber = "09120001234",
            Email = "ship@example.com",
            PasswordHash = "h",
            IsActive = true,
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty
        };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Users.Add(customer);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "Mouse",
            Description = "M",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty,
            Batches = new List<ProductInventoryBatch>
            {
                new() { BatchNumber = "B1", SellingPrice = 5_000_000m, CostPrice = 4_000_000m, Currency = "IRR", PricingTier = "retail", EffectiveDate = DateTime.UtcNow, Quantity = 10, Notes = string.Empty }
            },
            Stocks = new List<ProductStock>
            {
                new() { Quantity = 10, ReservedQuantity = 0, RowVersion = new byte[] { 1 } }
            }
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var financeService = new FinanceService(_unitOfWork);
        await financeService.EnsureDefaultsAsync();

        var orderService = new OrderService(
            _unitOfWork,
            new Mock<IBasketService>().Object,
            _mapper,
            new Mock<IRedisCacheService>().Object,
            financeService);

        // Tipax order below 150M IRR threshold => 0 shipping added to online total, IsShippingFreightCollect = true
        var tipaxCheckout = await orderService.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "cash",
            ShippingMethod = "تیپاکس",
            ShippingAmount = 2_100_000m, // Client-supplied fee ignored; Tipax is COD/freight-collect
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 1, Price = 5_000_000m }
            }
        });
        Assert.Equal(0m, tipaxCheckout.Order.ShippingAmount);
        Assert.Equal(5_000_000m, tipaxCheckout.Order.FinalTotal);
        Assert.True(tipaxCheckout.IsShippingFreightCollect);

        // Standard order below 150M IRR threshold => 2,200,000 IRR (220,000 Toman) added
        var standardCheckout = await orderService.CreateStorefrontOrderCheckoutAsync(new CreateStorefrontOrderRequest
        {
            UserId = customer.Id,
            PaymentMethod = "cash",
            ShippingMethod = "standard",
            Items = new List<CreateStorefrontOrderItemRequest>
            {
                new() { ProductId = product.Id, Quantity = 1, Price = 5_000_000m }
            }
        });
        Assert.Equal(2_200_000m, standardCheckout.Order.ShippingAmount);
        Assert.Equal(7_200_000m, standardCheckout.Order.FinalTotal);
        Assert.False(standardCheckout.IsShippingFreightCollect);
    }

    [Fact]
    public async Task GlobalSearch_SearchesProductsCategoriesAndActiveBanners_Caches30s_AndSetsCacheControl()
    {
        var methodInfo = typeof(ProductController).GetMethod(nameof(ProductController.GlobalSearch))!;
        Assert.NotNull(methodInfo.GetCustomAttribute<AllowAnonymousAttribute>());
        var routes = methodInfo.GetCustomAttributes<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>()
            .Select(a => a.Template)
            .ToList();
        Assert.Contains("/api/products/global-search", routes);

        // Seed Categories (6 matching to verify max 5 limit!), Brands, Tags, AttributeValues, Products, and Banners (4 active matching + 1 inactive + 1 expired)
        var brands = new[]
        {
            new Brand { Name = "DariaBrand", Description = "B1" },
            new Brand { Name = "OtherBrand", Description = "B2" }
        };
        _dbContext.Brands.AddRange(brands);

        var categories = new[]
        {
            new Category { Name = "موبایل", Description = "Mobile" },
            new Category { Name = "گوشی موبایل", Description = "Phones" },
            new Category { Name = "لوازم موبایل", Description = "Acc" },
            new Category { Name = "کیف موبایل", Description = "Cases" },
            new Category { Name = "شارژر موبایل", Description = "Chargers" },
            new Category { Name = "گلس موبایل", Description = "Screen protectors" },
            new Category { Name = "عطر", Description = "Perfume" }
        };
        _dbContext.Categories.AddRange(categories);
        await _dbContext.SaveChangesAsync();

        var tag = new Tag { Name = "موبایل گیمینگ", Description = "Gaming", Color = "#111" };
        var attrDef = new AttributeDefinition
        {
            Code = "chipset",
            Name = "Chipset",
            DataType = AttributeDataType.String,
            IsSearchable = true
        };
        _dbContext.Tags.Add(tag);
        _dbContext.AttributeDefinitions.Add(attrDef);
        await _dbContext.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var pByName = new Product
        {
            Name = "موبایل سامسونگ S25",
            Description = "Phone",
            CategoryId = categories[6].Id, // in عطر so match comes strictly from Name!
            BrandId = brands[1].Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            WarrantyName = "داریا همراه",
            WarrantyDurationMonths = 18,
            StorageLocationNote = string.Empty,
            Images = new List<ProductImage> { new() { ImageUrl = "images/products/s25.webp", IsPrimary = true } },
            Batches = new List<ProductInventoryBatch>
            {
                new() { BatchNumber = "B1", SellingPrice = 800_000m, CostPrice = 1_000_000m, Currency = "IRR", PricingTier = "retail", EffectiveDate = now, Quantity = 3, Notes = string.Empty }
            }
        };
        var pByBrand = new Product
        {
            Name = "تبلت A1",
            Description = "Tablet",
            CategoryId = categories[6].Id,
            BrandId = brands[0].Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty
        };
        var pByCategory = new Product
        {
            Name = "پاوربانک 20000",
            Description = "Powerbank",
            CategoryId = categories[0].Id, // موبایل
            BrandId = brands[1].Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty
        };
        var pByTag = new Product
        {
            Name = "فن خنک‌کننده",
            Description = "Cooler",
            CategoryId = categories[6].Id,
            BrandId = brands[1].Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty,
            Tags = new List<ProductTag> { new() { TagId = tag.Id } }
        };
        var pByWarranty = new Product
        {
            Name = "ساعت هوشمند",
            Description = "Watch",
            CategoryId = categories[6].Id,
            BrandId = brands[1].Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            WarrantyName = "گارانتی موبایل پلاس",
            WarrantyDurationMonths = 12,
            StorageLocationNote = string.Empty
        };
        var pByAttr = new Product
        {
            Name = "مودم 5G",
            Description = "Modem",
            CategoryId = categories[6].Id,
            BrandId = brands[1].Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty,
            AttributeValues = new List<ProductAttributeValue>
            {
                new() { AttributeDefinitionId = attrDef.Id, StringValue = "موبایل اسنپدراگون" }
            }
        };
        var pInactive = new Product
        {
            Name = "موبایل غیرفعال",
            Description = "Inactive",
            CategoryId = categories[0].Id,
            BrandId = brands[1].Id,
            IsActive = false,
            Status = ProductStatus.Inactive,
            Availability = ProductAvailability.Unavailable,
            StorageLocationNote = string.Empty
        };

        _dbContext.Products.AddRange(pByName, pByBrand, pByCategory, pByTag, pByWarranty, pByAttr, pInactive);

        _dbContext.Banners.AddRange(
            new Banner { Name = "فروش ویژه موبایل", Description = "تخفیف", Link = "/mobile-sale", ImageUrl = "images/banners/b1.webp", IsActive = true, Priority = 10 },
            new Banner { Name = "جشنواره بهاری", Description = "بهترین لوازم موبایل", Link = "/spring", ImageUrl = "images/banners/b2.webp", IsActive = true, Priority = 9 },
            new Banner { Name = "کمپین دیجیتال", Description = "ارسال فوری", Link = "/category/موبایل", ImageUrl = "images/banners/b3.webp", IsActive = true, Priority = 8 },
            new Banner { Name = "بنر چهارم موبایل", Description = "تخفیف ویژه", Link = "/fourth", ImageUrl = "images/banners/b4.webp", IsActive = true, Priority = 1 },
            new Banner { Name = "بنر غیرفعال موبایل", Description = "خاموش", Link = "/off", ImageUrl = "images/banners/b5.webp", IsActive = false, Priority = 100 },
            new Banner { Name = "بنر منقضی موبایل", Description = "تمام شده", Link = "/expired", ImageUrl = "images/banners/b6.webp", IsActive = true, EndDate = now.AddDays(-1), Priority = 99 }
        );
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        // Add telemetry interceptor to verify 2nd cached call hits 0 SQL queries
        var telemetryStore = new DbTelemetryStore();
        var interceptor = new DbTelemetryInterceptor(telemetryStore);
        var telemetryOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(interceptor)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using var meteredDb = new SqliteTestAppDbContext(telemetryOptions);
        var meteredUow = new UnitOfWork(meteredDb, new Mock<IDistributedCache>().Object);
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var productService = new ProductService(meteredUow, _mapper, _imageHelperMock.Object, memoryCache: memoryCache);

        var controller = new ProductController(
            productService,
            null!, null!, null!, null!, null!, null!, null!, null!, null!,
            _imageHelperMock.Object,
            new HomeCacheService(memoryCache))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // Act 1: Search "موبایل" with limit=3 -> matches 5 active products (Name, Category, Tag, Warranty, AttrValue), returns 3 slim cards, 5 categories, 3 banners
        var actionResult = await controller.GlobalSearch("موبایل", limit: 3);
        var ok = Assert.IsType<OkObjectResult>(actionResult.Result);
        Assert.Equal("public, max-age=30, stale-while-revalidate=60", controller.Response.Headers.CacheControl.ToString());

        var payload = Assert.IsType<GlobalSearchResponseDto>(ok.Value);
        Assert.Equal("موبایل", payload.Query);
        Assert.Equal(5, payload.TotalProducts);
        Assert.Equal(3, payload.Products.Count);
        Assert.Equal(5, payload.Categories.Count);
        Assert.Equal(3, payload.Banners.Count);

        // Verify slim ProductCardDto fields (warrantyLabel, thumbnailUrl, price, discountPrice, isInStock)
        var s25 = payload.Products.First(p => p.Name == "موبایل سامسونگ S25");
        Assert.Equal("images/products/s25_thumb.webp", s25.ThumbnailUrl);
        Assert.Equal(1_000_000m, s25.Price);
        Assert.Equal(800_000m, s25.DiscountPrice);
        Assert.Equal("گارانتی 18 ماهه داریا همراه", s25.WarrantyLabel);
        Assert.True(s25.IsInStock);
        Assert.Null(s25.ContentBlocks);

        // Inactive & expired banners must NOT appear; top 3 active by Priority appear
        Assert.DoesNotContain(payload.Banners, b => b.Title.Contains("غیرفعال") || b.Title.Contains("منقضی") || b.Title.Contains("چهارم"));

        // Act 2: Repeat identical search (with extra spaces) -> served from 30s IMemoryCache with ZERO SQL queries!
        var snapshotBefore = telemetryStore.GetSnapshot();
        var cachedResult = await controller.GlobalSearch("  موبایل   ", limit: 3);
        Assert.IsType<OkObjectResult>(cachedResult.Result);
        var snapshotAfter = telemetryStore.GetSnapshot();
        Assert.Equal(snapshotBefore.TotalQueriesTracked, snapshotAfter.TotalQueriesTracked);

        // Act 3: Category Slug search ("mobile") + Brand search ("DariaBrand")
        var bySlug = Assert.IsType<GlobalSearchResponseDto>(
            Assert.IsType<OkObjectResult>((await controller.GlobalSearch("mobile", limit: 8)).Result).Value);
        Assert.Contains(bySlug.Categories, c => c.Name == "موبایل");

        var byBrand = Assert.IsType<GlobalSearchResponseDto>(
            Assert.IsType<OkObjectResult>((await controller.GlobalSearch("DariaBrand", limit: 8)).Result).Value);
        Assert.Equal(1, byBrand.TotalProducts);
        Assert.Equal("تبلت A1", Assert.Single(byBrand.Products).Name);

        // Act 4: Empty query safely returns empty without throwing or scanning
        var empty = Assert.IsType<GlobalSearchResponseDto>(
            Assert.IsType<OkObjectResult>((await controller.GlobalSearch("   ", limit: 8)).Result).Value);
        Assert.Empty(empty.Products);
        Assert.Empty(empty.Categories);
        Assert.Empty(empty.Banners);
        Assert.Equal(0, empty.TotalProducts);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
