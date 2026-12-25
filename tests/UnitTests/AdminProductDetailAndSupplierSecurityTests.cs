using System.Reflection;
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
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Presentation.Controllers;
using Presentation.Helpers;
using Xunit;

namespace UnitTests;

public class AdminProductDetailAndSupplierSecurityTests : IDisposable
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

    public AdminProductDetailAndSupplierSecurityTests()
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
            .Returns((string? url) => string.IsNullOrWhiteSpace(url) ? null : url.Trim().Replace('\\', '/').TrimStart('/'));
        _imageHelperMock
            .Setup(x => x.GetThumbnailUrl(It.IsAny<string?>()))
            .Returns((string? url) => url);
    }

    [Fact]
    public async Task AdminDetail_ReturnsFullSensitiveFields_PreservesZeroStockLocation_SkipsCache_AndKeepsPublicDetailClean()
    {
        var user = new User
        {
            Id = "sup-user-1",
            Username = "supuser",
            PhoneNumber = "09120000055",
            Email = "sup@example.com",
            PasswordHash = "hash",
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            IsActive = true
        };
        var user2 = new User
        {
            Id = "sup-user-2",
            Username = "supuser2",
            PhoneNumber = "09120000056",
            Email = "sup2@example.com",
            PasswordHash = "hash",
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            IsActive = true
        };
        var category = new Category { Name = "Coffee", Description = "Beans" };
        var brand = new Brand { Name = "RoastCo", Description = "Roastery" };
        var supplier = new Supplier
        {
            Name = "Active Supplier",
            Email = "s@example.com",
            Phone = "02111111111",
            Address = "Tehran",
            UserId = user.Id
        };
        var deletedSupplier = new Supplier
        {
            Name = "Deleted Supplier",
            Email = "old@example.com",
            Phone = "02122222222",
            Address = "Tehran",
            UserId = user2.Id
        };
        var space = new StorageSpace { Name = "Main Hall", Code = "MH", Address = "Tehran", Description = string.Empty, Capacity = 500, Used = 0 };
        _dbContext.Users.AddRange(user, user2);
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        _dbContext.Suppliers.AddRange(supplier, deletedSupplier);
        _dbContext.StorageSpaces.Add(space);
        await _dbContext.SaveChangesAsync();

        var zone = new StorageZone { Name = "Zone A", Code = "ZA", Description = string.Empty, SpaceId = space.Id };
        _dbContext.StorageZones.Add(zone);
        await _dbContext.SaveChangesAsync();

        var shelf = new Shelf { Name = "Shelf 1", Code = "S-01", SpaceId = space.Id, ZoneId = zone.Id, Capacity = 100, Used = 0 };
        _dbContext.Shelves.Add(shelf);
        await _dbContext.SaveChangesAsync();

        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var homeCache = new Mock<IHomeCacheService>();
        var productService = new ProductService(_unitOfWork, _mapper, _imageHelperMock.Object, homeCache.Object, null, memoryCache);

        // Create inactive zero-stock product with location, reorder level, quantity unit, supplier, and batch cost price
        var created = await productService.AddProductAsync(new CreateProductRequest
        {
            Name = "Espresso Blend",
            Description = "Rich",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = supplier.Id,
            Status = "inactive",
            Availability = "outofstock",
            HasExpirationDate = true,
            PricingStrategy = "fifo",
            ReorderLevel = 12,
            Location = "Aisle 3",
            Stock = new StockDto
            {
                Quantity = 0,
                ReorderThreshold = 12,
                SpaceId = space.Id,
                ZoneId = zone.Id,
                ShelfId = shelf.Id,
                QuantityUnit = "kg"
            },
            Prices = new List<PriceDto>
            {
                new()
                {
                    BatchNumber = "EB-01",
                    CostPrice = 320_000m,
                    Amount = 480_000m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow.Date,
                    ExpiryDate = DateTime.UtcNow.Date.AddMonths(6),
                    Quantity = 0,
                    SoldQuantity = 0,
                    Notes = "Initial zero batch"
                }
            }
        });

        // Add a soft-deleted earlier ProductSupplier row to prove mapping ignores deleted links
        _dbContext.ProductSuppliers.Add(new ProductSupplier
        {
            ProductId = created.Id,
            SupplierId = deletedSupplier.Id,
            IsDeleted = true
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        // 1. Admin detail returns inactive product, skips product:detail:{id} cache, and returns full fields + fallback names
        var adminDetail = await productService.GetProductAdminDetailByIdAsync(created.Id);
        Assert.False(memoryCache.TryGetValue(ProductStockHelper.GetProductDetailCacheKey(created.Id), out _));
        Assert.Equal("inactive", adminDetail.Status);
        Assert.Equal(supplier.Id, adminDetail.SupplierId);
        Assert.Equal("Active Supplier", adminDetail.SupplierName);
        Assert.Equal(12, adminDetail.ReorderLevel);
        Assert.Equal("Aisle 3", adminDetail.Location);
        Assert.NotNull(adminDetail.Stock);
        Assert.Equal(0, adminDetail.Stock!.Quantity);
        Assert.Equal(12, adminDetail.Stock.ReorderThreshold);
        Assert.Equal(space.Id, adminDetail.Stock.SpaceId);
        Assert.Equal("Main Hall", adminDetail.Stock.SpaceName);
        Assert.Equal(zone.Id, adminDetail.Stock.ZoneId);
        Assert.Equal("Zone A", adminDetail.Stock.ZoneName);
        Assert.Equal(shelf.Id, adminDetail.Stock.ShelfId);
        Assert.Equal("S-01", adminDetail.Stock.ShelfCode);
        Assert.Equal("kg", adminDetail.Stock.QuantityUnit);
        var batch = Assert.Single(adminDetail.Prices);
        Assert.Equal(320_000m, batch.CostPrice);
        Assert.Equal(480_000m, batch.Amount);

        // 2. GetProductByIdAsync also resolves inactive product by explicit ID
        var byId = await productService.GetProductByIdAsync(created.Id);
        Assert.Equal(created.Id, byId.Id);
        Assert.Equal("Active Supplier", byId.SupplierName);

        // 3. Public storefront /detail never exposes CostPrice, SupplierId/SupplierName, Stock/Space/Zone/Shelf, or ReorderLevel
        var publicDetail = await productService.GetProductDetailByIdAsync(created.Id);
        Assert.Empty(publicDetail.Prices);
        Assert.Equal(0, publicDetail.SupplierId);
        Assert.Null(publicDetail.SupplierName);
        Assert.Null(publicDetail.Stock);
        Assert.Null(publicDetail.ReorderLevel);
        Assert.Null(publicDetail.Location);

        // 4. UpdateProductAsync with SupplierId = 0 clears supplier without inserting invalid row and returns reloaded nav names
        var updated = await productService.UpdateProductAsync(created.Id, new UpdateProductRequest
        {
            Name = "Espresso Blend V2",
            Description = "Updated",
            CategoryId = category.Id,
            BrandId = brand.Id,
            SupplierId = 0,
            Status = "active",
            Availability = "available",
            ReorderLevel = 8,
            Stock = new StockDto
            {
                Quantity = 0,
                SpaceId = space.Id,
                ZoneId = zone.Id,
                ShelfId = shelf.Id,
                QuantityUnit = "gram"
            }
        });
        Assert.Equal(0, updated.SupplierId);
        Assert.Null(updated.SupplierName);
        Assert.Equal("Coffee", updated.CategoryName);
        Assert.Equal("RoastCo", updated.BrandName);
        Assert.Equal(8, updated.ReorderLevel);
        Assert.Equal("gram", updated.Stock!.QuantityUnit);
        Assert.Equal("S-01", updated.Stock.ShelfCode);
    }

    [Fact]
    public void AdminDetailAndSupplierController_EnforceExpectedAuthAndPermissionAttributes()
    {
        var adminDetailMethod = typeof(ProductController).GetMethod(nameof(ProductController.GetProductAdminDetailById))!;
        Assert.NotNull(adminDetailMethod.GetCustomAttribute<AuthorizeAttribute>());
        Assert.NotNull(adminDetailMethod.GetCustomAttribute<PrivateNoStoreAttribute>());
        Assert.Null(adminDetailMethod.GetCustomAttribute<AllowAnonymousAttribute>());
        var adminDetailPerm = adminDetailMethod.GetCustomAttribute<RequirePermissionAttribute>();
        Assert.NotNull(adminDetailPerm);
        Assert.Contains(PermissionCatalog.CatalogProductsRead, adminDetailPerm!.AcceptedPermissions);
        Assert.Contains(PermissionCatalog.CatalogProductsWrite, adminDetailPerm.AcceptedPermissions);
        Assert.Contains(PermissionCatalog.CatalogProductsUpdate, adminDetailPerm.AcceptedPermissions);

        var supplierController = typeof(SupplierController);
        Assert.NotNull(supplierController.GetCustomAttribute<AuthorizeAttribute>());

        var getSuppliers = supplierController.GetMethod(nameof(SupplierController.GetAllSuppliers))!;
        var rolesAttr = getSuppliers.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(rolesAttr);
        Assert.Equal("Admin,Manager,Accountant", rolesAttr!.Roles);

        var addSupplier = supplierController.GetMethod(nameof(SupplierController.AddSupplier))!;
        Assert.Contains(PermissionCatalog.SuppliersWrite, addSupplier.GetCustomAttribute<RequirePermissionAttribute>()!.AcceptedPermissions);

        var approveSupplier = supplierController.GetMethod(nameof(SupplierController.ApproveSupplier))!;
        Assert.Contains(PermissionCatalog.SuppliersUpdate, approveSupplier.GetCustomAttribute<RequirePermissionAttribute>()!.AcceptedPermissions);

        var deleteSupplier = supplierController.GetMethod(nameof(SupplierController.DeleteSupplier))!;
        Assert.Contains(PermissionCatalog.SuppliersDelete, deleteSupplier.GetCustomAttribute<RequirePermissionAttribute>()!.AcceptedPermissions);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }
}
