using System.Diagnostics;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace UnitTests;

public class CategoryServiceTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly CategoryService _categoryService;
    private readonly Mock<IImageHelper> _mockImageHelper;
    private readonly ITestOutputHelper _output;

    public CategoryServiceTests(ITestOutputHelper output)
    {
        _output = output;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);

        var mockCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockCache.Object);

        var config = new TypeAdapterConfig();
        new CategoryMappingProfile().Register(config);
        new ProductMappingProfile().Register(config);
        new BrandMappingProfile().Register(config);
        var mapper = new ServiceMapper(null!, config);

        _mockImageHelper = new Mock<IImageHelper>();
        var mockCurrentUserService = new Mock<ICurrentUserService>();

        _categoryService = new CategoryService(_unitOfWork, mockCurrentUserService.Object, mapper, _mockImageHelper.Object);
    }

    [Fact]
    public async Task GetCategoriesWithProductCount_ReturnsCorrectCounts()
    {
        // Seed 50 categories
        for (int i = 1; i <= 50; i++)
        {
            _dbContext.Categories.Add(new Category
            {
                Id = i,
                Name = $"Category {i}",
                Description = $"Description {i}",
                ParentId = i > 1 ? 1 : null,
                CreatedTime = DateTime.UtcNow
            });
        }

        // Seed products: Category c gets c * 2 active products + 1 inactive product
        for (int c = 1; c <= 50; c++)
        {
            int activeCount = (c % 5 == 0) ? 0 : c * 2; // Every 5th category has 0 active products
            for (int p = 1; p <= activeCount; p++)
            {
                _dbContext.Products.Add(new Product
                {
                    Name = $"Product {c}_{p}",
                    Description = "Desc",
                    CategoryId = c,
                    IsActive = true,
                    StorageLocationNote = ""
                });
            }

            // Inactive products (should NOT be counted)
            _dbContext.Products.Add(new Product
            {
                Name = $"Inactive Product {c}",
                Description = "Desc",
                CategoryId = c,
                IsActive = false,
                StorageLocationNote = ""
            });
        }

        await _dbContext.SaveChangesAsync();

        var sw = Stopwatch.StartNew();
        var result = await _categoryService.GetCategoriesWithProductCount();
        sw.Stop();

        _output.WriteLine($"GetCategoriesWithProductCount took: {sw.ElapsedMilliseconds} ms ({sw.Elapsed.TotalMicroseconds} us)");

        Assert.Equal(50, result.Count);
        for (int c = 1; c <= 50; c++)
        {
            var catDto = result.FirstOrDefault(x => x.Id == c);
            Assert.NotNull(catDto);
            Assert.Equal($"Category {c}", catDto.Name);

            int expectedCount = (c % 5 == 0) ? 0 : c * 2;
            Assert.Equal(expectedCount, catDto.ProductCount);
        }
    }

    [Fact]
    public async Task GetAllCategoriesWithDetailsAsync_ReturnsCategoriesWithRelativeImagePaths_NeverBase64()
    {
        for (int i = 1; i <= 100; i++)
        {
            _dbContext.Categories.Add(new Category
            {
                Id = i,
                Name = $"Category {i:D3}",
                Description = $"Description {i}",
                ImageUrl = $"images/categories/cat_{i % 10}.webp",
                IsDeleted = false,
                CreatedTime = DateTime.UtcNow
            });
        }
        await _dbContext.SaveChangesAsync();

        var sw = Stopwatch.StartNew();
        var result = await _categoryService.GetAllCategoriesWithDetailsAsync();
        sw.Stop();

        _output.WriteLine($"GetAllCategoriesWithDetailsAsync took: {sw.ElapsedMilliseconds} ms ({sw.Elapsed.TotalMicroseconds} us)");

        Assert.Equal(100, result.Count);
        foreach (var cat in result)
        {
            Assert.NotNull(cat.Image);
            Assert.StartsWith("images/categories/cat_", cat.Image);
            Assert.DoesNotContain("data:", cat.Image);
        }

        _mockImageHelper.Verify(x => x.GetImagesBase64Async(It.IsAny<IEnumerable<string>>()), Times.Never);
    }

    [Fact]
    public async Task AddCategoryAsync_AcceptsPreUploadedRelativePath_WithoutCallingSaveBase64Image()
    {
        var dto = new CategoryDto
        {
            Name = "Smartphones",
            Description = "Phones",
            Image = "images/categories/category-abc123.webp"
        };

        await _categoryService.AddCategoryAsync(dto);

        var saved = await _dbContext.Categories.FirstOrDefaultAsync(c => c.Name == "Smartphones");
        Assert.NotNull(saved);
        Assert.Equal("images/categories/category-abc123.webp", saved!.ImageUrl);
        _mockImageHelper.Verify(x => x.SaveBase64Image(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task GetCategoryPageDataAsync_CoffeeCategory_ReturnsRootAndSubcategoryProducts()
    {
        var brand = new Brand { Id = 1, Name = "Test Brand", Description = "Brand" };
        _dbContext.Brands.Add(brand);

        // Seed Coffee root category and subcategories
        var rootCoffee = new Category
        {
            Id = 10,
            Name = "قهوه و نوشیدنی",
            Description = "Coffee Root Category",
            IsDeleted = false
        };
        var subBeans = new Category
        {
            Id = 11,
            Name = "دان قهوه",
            Description = "Coffee Beans",
            ParentId = 10,
            IsDeleted = false
        };
        var subGround = new Category
        {
            Id = 12,
            Name = "قهوه آسیاب شده",
            Description = "Ground Coffee",
            ParentId = 10,
            IsDeleted = false
        };
        var otherCategory = new Category
        {
            Id = 20,
            Name = "موبایل",
            Description = "Mobile Phones",
            IsDeleted = false
        };

        _dbContext.Categories.AddRange(rootCoffee, subBeans, subGround, otherCategory);

        // Seed products across categories
        var p1 = new Product { Id = 101, Name = "Espresso Beans", Description = "Rich espresso", CategoryId = 11, BrandId = 1, IsActive = true, IsDeleted = false, StorageLocationNote = "" };
        var p2 = new Product { Id = 102, Name = "Turkish Coffee", Description = "Fine ground", CategoryId = 12, BrandId = 1, IsActive = true, IsDeleted = false, StorageLocationNote = "" };
        var p3 = new Product { Id = 103, Name = "iPhone 15", Description = "Smartphone", CategoryId = 20, BrandId = 1, IsActive = true, IsDeleted = false, StorageLocationNote = "" };

        _dbContext.Products.AddRange(p1, p2, p3);
        await _dbContext.SaveChangesAsync();

        var result = await _categoryService.GetCategoryPageDataAsync("coffee");

        Assert.NotNull(result);
        Assert.NotNull(result.Category);
        Assert.Equal("قهوه و نوشیدنی", result.Category.Name);
        Assert.Equal(2, result.Products.Count);
        Assert.Contains(result.Products, p => p.Id == 101);
        Assert.Contains(result.Products, p => p.Id == 102);
        Assert.DoesNotContain(result.Products, p => p.Id == 103);
    }

    [Fact]
    public async Task GetCategoryPageDataAsync_WithMultipleCategories_ReturnsAllAttributeDefinitions()
    {
        var rootCategory = new Category { Id = 100, Name = "Electronics", Description = "Electronics Root", IsDeleted = false };
        _dbContext.Categories.Add(rootCategory);

        for (int i = 1; i <= 20; i++)
        {
            var subCategory = new Category
            {
                Id = 100 + i,
                Name = $"SubCategory {i}",
                Description = $"Description {i}",
                ParentId = 100,
                IsDeleted = false
            };
            _dbContext.Categories.Add(subCategory);

            var attrDef = new AttributeDefinition
            {
                Id = i,
                Code = $"attr_{i}",
                Name = $"Attribute {i}",
                DataType = AttributeDataType.String,
                IsFilterable = true
            };
            _dbContext.AttributeDefinitions.Add(attrDef);

            var catAttrDef = new CategoryAttributeDefinition
            {
                Id = i,
                CategoryId = subCategory.Id,
                AttributeDefinitionId = attrDef.Id,
                IsFilterable = true,
                SortOrder = i
            };
            _dbContext.CategoryAttributeDefinitions.Add(catAttrDef);
        }

        await _dbContext.SaveChangesAsync();

        var sw = Stopwatch.StartNew();
        var result = await _categoryService.GetCategoryPageDataAsync("Electronics");
        sw.Stop();

        _output.WriteLine($"GetCategoryPageDataAsync for 21 categories took: {sw.ElapsedMilliseconds} ms ({sw.Elapsed.TotalMicroseconds} us)");

        Assert.NotNull(result);
        Assert.Equal(20, result.AttributeDefinitions.Count);
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
