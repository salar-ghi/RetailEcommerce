using Application.DTOs;
using Application.Helper;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Mapster;
using MapsterMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;

namespace UnitTests;

public class ProductBatchImageOptimizationTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly Mock<IImageHelper> _mockImageHelper;
    private readonly ProductService _productService;

    public ProductBatchImageOptimizationTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);

        var mockCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockCache.Object);

        var config = new TypeAdapterConfig();
        new ProductMappingProfile().Register(config);
        var mapper = new ServiceMapper(null!, config);

        _mockImageHelper = new Mock<IImageHelper>();
        _mockImageHelper
            .Setup(x => x.GetThumbnailUrl(It.IsAny<string?>()))
            .Returns((string? url) => string.IsNullOrWhiteSpace(url) ? null : url.Replace(".webp", "_thumb.webp"));

        _productService = new ProductService(_unitOfWork, mapper, _mockImageHelper.Object);
    }

    [Fact]
    public async Task GetAllProductsAsync_ReturnsRelativePathsAndThumbnails_NeverBase64()
    {
        // Arrange
        var category = new Category { Id = 1, Name = "Perfume", Description = "Perfume Category" };
        var brand = new Brand { Id = 1, Name = "Dior", Description = "Brand Dior" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);

        for (int i = 1; i <= 5; i++)
        {
            var product = new Product
            {
                Name = $"Product {i}",
                Description = $"Desc {i}",
                IsActive = true,
                IsDeleted = false,
                CategoryId = 1,
                BrandId = 1,
                StorageLocationNote = "",
                Images = new List<ProductImage>
                {
                    new() { ImageUrl = $"images/products/p{i}_1.webp", IsPrimary = true },
                    new() { ImageUrl = $"images/products/p{i}_2.webp", IsPrimary = false }
                }
            };
            _dbContext.Products.Add(product);
        }
        await _dbContext.SaveChangesAsync();

        // Act
        var result = (await _productService.GetAllProductsAsync()).ToList();

        // Assert
        Assert.Equal(5, result.Count);
        _mockImageHelper.Verify(x => x.GetImagesBase64Async(It.IsAny<IEnumerable<string>>()), Times.Never);
        _mockImageHelper.Verify(x => x.GetImageBase64(It.IsAny<string>()), Times.Never);
        Assert.All(result, p =>
        {
            Assert.NotNull(p.Images);
            Assert.Equal(2, p.Images.Count);
            Assert.StartsWith("images/products/", p.Images[0]);
            Assert.DoesNotContain("data:", p.Images[0]);
            Assert.EndsWith("_thumb.webp", p.ThumbnailUrl);
        });
    }

    [Fact]
    public async Task GetHomeCategoryProductsAsync_ReturnsLightweightSummariesCappedAtTakeLimit()
    {
        // Arrange
        var category = new Category { Id = 10, Name = "کالای دیجیتال", Description = "Digital" };
        var brand = new Brand { Id = 10, Name = "Sony", Description = "Brand" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);

        for (int i = 1; i <= 15; i++)
        {
            _dbContext.Products.Add(new Product
            {
                Name = $"Digital Item {i}",
                Description = new string('x', 5000),
                IsActive = true,
                IsDeleted = false,
                CategoryId = 10,
                BrandId = 10,
                StorageLocationNote = "",
                Images = new List<ProductImage>
                {
                    new() { ImageUrl = $"images/products/d{i}_primary.webp", IsPrimary = true },
                    new() { ImageUrl = $"images/products/d{i}_extra.webp", IsPrimary = false }
                },
                Batches = new List<ProductInventoryBatch>
                {
                    new() { BatchNumber = $"B{i}", SellingPrice = 1000 + i, CostPrice = 1200 + i, Quantity = 5, Currency = "IRR", PricingTier = "retail", EffectiveDate = DateTime.UtcNow, Notes = string.Empty }
                }
            });
        }
        await _dbContext.SaveChangesAsync();

        // Act
        var summaries = await _productService.GetHomeCategoryProductsAsync("کالای دیجیتال", take: 10);

        // Assert
        Assert.Equal(10, summaries.Count);
        Assert.All(summaries, s =>
        {
            Assert.StartsWith("images/products/", s.PrimaryImageUrl);
            Assert.EndsWith("_primary.webp", s.PrimaryImageUrl);
            Assert.NotEmpty(s.Prices);
        });
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
