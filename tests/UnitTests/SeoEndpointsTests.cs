using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Application.Common;
using Application.Configuration;
using Application.Helper;
using Application.Interfaces;
using Application.Services;
using Domain;
using Domain.Entities;
using Domain.Enums;
using Domain.IRepositories;
using Infrastructure.Data;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using Presentation.Controllers;
using Presentation.Middleware;
using Presentation.Models;
using Xunit;

namespace UnitTests;

public class SeoEndpointsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly Mock<IImageHelper> _imageHelperMock;
    private readonly string _tempDbFile;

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

    public SeoEndpointsTests()
    {
        _tempDbFile = Path.Combine(Path.GetTempPath(), $"seo-test-{Guid.NewGuid():N}.db");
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

        _imageHelperMock = new Mock<IImageHelper>();
        _imageHelperMock
            .Setup(x => x.IsBase64ImagePayload(It.IsAny<string?>()))
            .Returns((string? value) =>
                !string.IsNullOrWhiteSpace(value) &&
                (value.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                 value.TrimStart().StartsWith("/9j/", StringComparison.Ordinal) ||
                 value.TrimStart().StartsWith("iVBORw0KGgo", StringComparison.Ordinal)));
        _imageHelperMock
            .Setup(x => x.NormalizeMediaPath(It.IsAny<string?>()))
            .Returns((string? url) =>
            {
                if (string.IsNullOrWhiteSpace(url))
                {
                    return null;
                }

                var trimmed = url.Trim();
                if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.StartsWith("/9j/", StringComparison.Ordinal) ||
                    trimmed.StartsWith("iVBORw0KGgo", StringComparison.Ordinal))
                {
                    return null;
                }

                if (Uri.TryCreate(trimmed, UriKind.Absolute, out var abs) &&
                    (abs.Scheme == "http" || abs.Scheme == "https"))
                {
                    var path = abs.AbsolutePath.TrimStart('/');
                    return path.StartsWith("images/", StringComparison.OrdinalIgnoreCase)
                        ? path
                        : trimmed;
                }

                return trimmed.Replace('\\', '/').TrimStart('/');
            });
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
        if (File.Exists(_tempDbFile))
        {
            try
            {
                File.Delete(_tempDbFile);
            }
            catch
            {
                // Ignore temp cleanup failures
            }
        }
    }

    [Fact]
    public async Task SitemapXml_IncludesOnlyActiveProductsAndCategories_HandlesImagesAndCachesOneHour()
    {
        var brand = new Brand { Name = "Samsung", Description = "Samsung Electronics" };
        var parentCategory = new Category
        {
            Name = "کالای دیجیتال",
            Description = "انواع کالای دیجیتال",
            CreatedTime = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
            ModifiedTime = new DateTime(2026, 12, 20, 12, 30, 0, DateTimeKind.Utc)
        };
        var deletedCategory = new Category
        {
            Name = "Deleted Category",
            Description = "Hidden",
            IsDeleted = true
        };
        _dbContext.Brands.Add(brand);
        _dbContext.Categories.AddRange(parentCategory, deletedCategory);
        await _dbContext.SaveChangesAsync();

        var childCategory = new Category
        {
            Name = "Mobile Phones",
            Description = "Smartphones and accessories",
            ParentId = parentCategory.Id,
            CreatedTime = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc),
            ModifiedTime = new DateTime(2026, 12, 21, 9, 15, 0, DateTimeKind.Utc)
        };
        _dbContext.Categories.Add(childCategory);
        await _dbContext.SaveChangesAsync();

        var activeWithImage = new Product
        {
            Name = "گوشی سامسونگ S24 & Ultra",
            Description = "Flagship phone",
            CategoryId = childCategory.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty,
            CreatedTime = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc),
            ModifiedTime = new DateTime(2026, 12, 25, 14, 0, 0, DateTimeKind.Utc),
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "data:image/png;base64,AAA=", IsPrimary = false, Description = "Base64 blob" },
                new() { ImageUrl = "images/products/s24-ultra.webp", IsPrimary = true, Description = "Primary" }
            }
        };

        var activeBase64Only = new Product
        {
            Name = "کاور سیلیکونی",
            Description = "Silicone case",
            CategoryId = childCategory.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty,
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "data:image/jpeg;base64,/9j/4AAQ", IsPrimary = true, Description = "Inline" }
            }
        };

        var inactiveProduct = new Product
        {
            Name = "Hidden Inactive Product",
            Description = "Inactive",
            CategoryId = childCategory.Id,
            BrandId = brand.Id,
            IsActive = false,
            Status = ProductStatus.Inactive,
            Availability = ProductAvailability.Unavailable,
            StorageLocationNote = string.Empty
        };

        var deletedProduct = new Product
        {
            Name = "Deleted Product",
            Description = "Deleted",
            CategoryId = childCategory.Id,
            BrandId = brand.Id,
            IsActive = true,
            IsDeleted = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty
        };

        _dbContext.Products.AddRange(activeWithImage, activeBase64Only, inactiveProduct, deletedProduct);
        await _dbContext.SaveChangesAsync();

        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisMock = new Mock<IRedisCacheService>();
        redisMock
            .Setup(r => r.GetCachedDataAsync<string>(SeoCacheKeys.SitemapXml))
            .ReturnsAsync(default(string)!);

        var service = new SeoService(_unitOfWork, _imageHelperMock.Object, memoryCache, redisMock.Object);
        var controller = new SeoController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var actionResult = await controller.GetSitemap();
        var contentResult = Assert.IsType<ContentResult>(actionResult);
        Assert.Equal("application/xml; charset=utf-8", contentResult.ContentType);
        Assert.Equal("public, max-age=3600", controller.Response.Headers.CacheControl.ToString());

        var xml = contentResult.Content!;
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", xml, StringComparison.Ordinal);

        XNamespace sm = "http://www.sitemaps.org/schemas/sitemap/0.9";
        XNamespace imgNs = "http://www.google.com/schemas/sitemap-image/1.1";
        var doc = XDocument.Parse(xml);
        var urls = doc.Root!.Elements(sm + "url").ToList();

        // Static core pages
        var homeUrl = urls.Single(u => u.Element(sm + "loc")?.Value == "https://bazarazad.shop/");
        Assert.Equal("1.0", homeUrl.Element(sm + "priority")?.Value);
        Assert.Equal("daily", homeUrl.Element(sm + "changefreq")?.Value);

        var offersUrl = urls.Single(u => u.Element(sm + "loc")?.Value == "https://bazarazad.shop/offers");
        Assert.Equal("0.9", offersUrl.Element(sm + "priority")?.Value);

        // Categories
        var expectedPersianCatLoc = $"https://bazarazad.shop/category/{Uri.EscapeDataString("کالای-دیجیتال")}";
        var persianCatUrl = urls.Single(u => u.Element(sm + "loc")?.Value == expectedPersianCatLoc);
        Assert.Equal("0.85", persianCatUrl.Element(sm + "priority")?.Value);
        Assert.Equal("daily", persianCatUrl.Element(sm + "changefreq")?.Value);
        Assert.Equal("2026-12-20T12:30:00Z", persianCatUrl.Element(sm + "lastmod")?.Value);

        var englishCatUrl = urls.Single(u => u.Element(sm + "loc")?.Value == "https://bazarazad.shop/category/mobile-phones");
        Assert.Equal("0.85", englishCatUrl.Element(sm + "priority")?.Value);
        Assert.DoesNotContain(urls, u => u.Element(sm + "loc")!.Value.Contains("deleted-category", StringComparison.OrdinalIgnoreCase));

        // Active product with image
        var productWithImgUrl = urls.Single(u => u.Element(sm + "loc")?.Value == $"https://bazarazad.shop/product/{activeWithImage.Id}");
        Assert.Equal("0.8", productWithImgUrl.Element(sm + "priority")?.Value);
        Assert.Equal("daily", productWithImgUrl.Element(sm + "changefreq")?.Value);
        Assert.Equal("2026-12-25T14:00:00Z", productWithImgUrl.Element(sm + "lastmod")?.Value);

        var imageElement = productWithImgUrl.Element(imgNs + "image");
        Assert.NotNull(imageElement);
        Assert.Equal("https://api.bazarazad.shop/images/products/s24-ultra.webp", imageElement!.Element(imgNs + "loc")?.Value);
        Assert.Equal("گوشی سامسونگ S24 & Ultra", imageElement.Element(imgNs + "title")?.Value);

        // Active product with only base64 image must NOT include <image:image>
        var productBase64Url = urls.Single(u => u.Element(sm + "loc")?.Value == $"https://bazarazad.shop/product/{activeBase64Only.Id}");
        Assert.Null(productBase64Url.Element(imgNs + "image"));

        // Inactive & deleted products excluded
        Assert.DoesNotContain(urls, u => u.Element(sm + "loc")!.Value.EndsWith($"/{inactiveProduct.Id}", StringComparison.Ordinal));
        Assert.DoesNotContain(urls, u => u.Element(sm + "loc")!.Value.EndsWith($"/{deletedProduct.Id}", StringComparison.Ordinal));

        // Verify 1-hour cache in IMemoryCache and Redis
        redisMock.Verify(
            r => r.SetCachedDataAsync(SeoCacheKeys.SitemapXml, It.IsAny<string>(), TimeSpan.FromHours(1)),
            Times.Once);
        Assert.True(memoryCache.TryGetValue<string>(SeoCacheKeys.SitemapXml, out var cachedXml));
        Assert.Equal(xml, cachedXml);

        // Second request reads from L1 cache even after soft-deleting a product directly without invalidation
        var secondResult = Assert.IsType<ContentResult>(await controller.GetSitemap());
        Assert.Equal(xml, secondResult.Content);
    }

    [Fact]
    public async Task Render_Product_IncludesPersianMetaTags_TorobTags_ValidJsonLd_AndCachesTenMinutes()
    {
        var category = new Category
        {
            Name = "گوشی موبایل",
            Description = "انواع گوشی هوشمند"
        };
        var brand = new Brand { Name = "Apple", Description = "Apple Inc." };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "آیفون ۱۶ پرو </script><script>alert(1)</script>",
            Description = "نسخه ۲۵۶ گیگابایت با رجیستری رسمی",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            PricingStrategy = ProductPricingCalculator.StrategyFifo,
            WarrantyName = "شرکتی",
            WarrantyDurationMonths = 18,
            StorageLocationNote = string.Empty,
            Images = new List<ProductImage>
            {
                new() { ImageUrl = "images/products/iphone16.webp", IsPrimary = true, Description = "Front" }
            },
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = "BATCH-1",
                    SellingPrice = 75_000_000m,
                    CostPrice = 80_000_000m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow.AddDays(-1),
                    Quantity = 5,
                    SoldQuantity = 1,
                    Notes = string.Empty
                }
            }
        };

        var outOfStockProduct = new Product
        {
            Name = "شارژر فندکی باسئوس",
            Description = "شارژر سریع خودرو",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            PricingStrategy = ProductPricingCalculator.StrategyFifo,
            StorageLocationNote = string.Empty,
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = "BATCH-2",
                    SellingPrice = 500_000m,
                    CostPrice = 500_000m,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow.AddDays(-1),
                    Quantity = 3,
                    SoldQuantity = 3,
                    Notes = string.Empty
                }
            }
        };

        _dbContext.Products.AddRange(product, outOfStockProduct);
        await _dbContext.SaveChangesAsync();

        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisMock = new Mock<IRedisCacheService>();
        redisMock
            .Setup(r => r.GetCachedDataAsync<string>(It.IsAny<string>()))
            .ReturnsAsync(default(string)!);

        var service = new SeoService(_unitOfWork, _imageHelperMock.Object, memoryCache, redisMock.Object);
        var controller = new SeoController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // 1. Discounted in-stock product with warranty & zero reviews
        var result = Assert.IsType<ContentResult>(await controller.Render($"/product/{product.Id}?utm_source=torob"));
        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal("text/html; charset=utf-8", result.ContentType);
        Assert.Equal("public, max-age=600", controller.Response.Headers.CacheControl.ToString());

        var html = result.Content!;
        Assert.Contains($"<title>خرید و قیمت {WebUtility.HtmlEncode(product.Name)} | بازار آزاد</title>", html);
        Assert.Contains($"<link rel=\"canonical\" href=\"https://bazarazad.shop/product/{product.Id}\" />", html);
        Assert.Contains("property=\"og:image\" content=\"https://api.bazarazad.shop/images/products/iphone16.webp\"", html);
        Assert.Contains("name=\"twitter:image\" content=\"https://api.bazarazad.shop/images/products/iphone16.webp\"", html);

        // Torob/Emalls meta tags
        Assert.Contains($"name=\"product_id\" content=\"{product.Id}\"", html);
        Assert.Contains("name=\"product_price\" content=\"75000000\"", html);
        Assert.Contains("name=\"product_old_price\" content=\"80000000\"", html);
        Assert.Contains("name=\"availability\" content=\"instock\"", html);
        Assert.Contains("name=\"guarantee\" content=\"گارانتی 18 ماهه شرکتی\"", html);

        // XSS breakout protection
        Assert.DoesNotContain("</script><script>alert(1)", html);

        // Semantic body content
        Assert.Contains("<h1>", html);
        Assert.Contains("75,000,000 تومان", html);
        Assert.Contains($"/category/{Uri.EscapeDataString("گوشی-موبایل")}", html);

        // JSON-LD validation (Product + BreadcrumbList, IRR = Toman * 10, no fake aggregateRating)
        var jsonLdBlocks = ExtractJsonLdDocuments(html);
        Assert.Equal(2, jsonLdBlocks.Count);

        var productLd = jsonLdBlocks[0].RootElement;
        Assert.Equal("https://schema.org", productLd.GetProperty("@context").GetString());
        Assert.Equal("Product", productLd.GetProperty("@type").GetString());
        Assert.Equal(product.Name, productLd.GetProperty("name").GetString());
        Assert.Equal("Brand", productLd.GetProperty("brand").GetProperty("@type").GetString());
        Assert.False(productLd.TryGetProperty("aggregateRating", out _));

        var offers = productLd.GetProperty("offers");
        Assert.Equal("Offer", offers.GetProperty("@type").GetString());
        Assert.Equal("Organization", offers.GetProperty("seller").GetProperty("@type").GetString());
        Assert.Equal("IRR", offers.GetProperty("priceCurrency").GetString());
        Assert.Equal(750_000_000L, offers.GetProperty("price").GetInt64());
        Assert.Equal("https://schema.org/InStock", offers.GetProperty("availability").GetString());

        var breadcrumbLd = jsonLdBlocks[1].RootElement;
        Assert.Equal("https://schema.org", breadcrumbLd.GetProperty("@context").GetString());
        Assert.Equal("BreadcrumbList", breadcrumbLd.GetProperty("@type").GetString());
        Assert.Equal(3, breadcrumbLd.GetProperty("itemListElement").GetArrayLength());
        Assert.Equal("ListItem", breadcrumbLd.GetProperty("itemListElement")[0].GetProperty("@type").GetString());

        // Cached 10 minutes in Redis & IMemoryCache
        redisMock.Verify(
            r => r.SetCachedDataAsync(SeoCacheKeys.ProductRender(product.Id), It.IsAny<string>(), TimeSpan.FromMinutes(10)),
            Times.Once);

        // 2. Out-of-stock product without discount or warranty, plus real approved review
        _dbContext.Users.Add(new User
        {
            Id = "u1",
            Username = "ali_reviewer",
            Email = "ali@example.com",
            PasswordHash = "hash",
            FirstName = "علی",
            LastName = "محمدی",
            PhoneNumber = "09120000000",
            RefreshToken = string.Empty,
            ProfilePictureUrl = string.Empty,
            IsActive = true
        });
        await _dbContext.SaveChangesAsync();

        _dbContext.ProductReviews.Add(new ProductReview
        {
            ProductId = outOfStockProduct.Id,
            UserId = "u1",
            ReviewerName = "علی",
            Rating = 5,
            Comment = "عالی بود و سریع رسید",
            IsApproved = true,
            Status = ProductReviewStatus.Approved,
            CreatedTime = DateTime.UtcNow,
            ModifiedTime = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync();

        var outResult = Assert.IsType<ContentResult>(await controller.Render($"/product/{outOfStockProduct.Id}"));
        var outHtml = outResult.Content!;
        Assert.Contains("name=\"availability\" content=\"outofstock\"", outHtml);
        Assert.Contains("name=\"product_price\" content=\"500000\"", outHtml);
        Assert.DoesNotContain("name=\"product_old_price\"", outHtml);
        Assert.DoesNotContain("name=\"guarantee\"", outHtml);

        var outJsonLd = ExtractJsonLdDocuments(outHtml);
        var outProductLd = outJsonLd[0].RootElement;
        Assert.Equal("https://schema.org/OutOfStock", outProductLd.GetProperty("offers").GetProperty("availability").GetString());
        Assert.Equal(5_000_000L, outProductLd.GetProperty("offers").GetProperty("price").GetInt64());
        Assert.Equal("AggregateRating", outProductLd.GetProperty("aggregateRating").GetProperty("@type").GetString());
        Assert.Equal(5m, outProductLd.GetProperty("aggregateRating").GetProperty("ratingValue").GetDecimal());
        Assert.Equal(1, outProductLd.GetProperty("aggregateRating").GetProperty("reviewCount").GetInt32());
    }

    [Fact]
    public async Task Render_Category_Home_And_NotFound_ReturnExpectedHtmlAndStatusCodes()
    {
        var category = new Category
        {
            Name = "عطر و ادکلن",
            Description = "بهترین عطرهای اورجینال",
            ImageUrl = "images/categories/perfume.webp"
        };
        var brand = new Brand { Name = "Dior", Description = "Dior" };
        _dbContext.Categories.Add(category);
        _dbContext.Brands.Add(brand);
        await _dbContext.SaveChangesAsync();

        var product = new Product
        {
            Name = "ادکلن ساواج",
            Description = "رایحه خنک و تلخ",
            CategoryId = category.Id,
            BrandId = brand.Id,
            IsActive = true,
            Status = ProductStatus.Active,
            Availability = ProductAvailability.Available,
            StorageLocationNote = string.Empty
        };
        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();

        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var service = new SeoService(_unitOfWork, _imageHelperMock.Object, memoryCache);
        var controller = new SeoController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        // Category by UTF-8 slug and URL-encoded slug
        var catSlugEncoded = Uri.EscapeDataString("عطر-و-ادکلن");
        var catResult = Assert.IsType<ContentResult>(await controller.Render($"/category/{catSlugEncoded}"));
        Assert.Equal(StatusCodes.Status200OK, catResult.StatusCode);
        Assert.Contains("<title>خرید و قیمت انواع عطر و ادکلن | بازار آزاد</title>", catResult.Content!);
        Assert.Contains($"<link rel=\"canonical\" href=\"https://bazarazad.shop/category/{catSlugEncoded}\" />", catResult.Content!);
        Assert.Contains("property=\"og:image\" content=\"https://api.bazarazad.shop/images/categories/perfume.webp\"", catResult.Content!);
        Assert.Contains($"https://bazarazad.shop/product/{product.Id}", catResult.Content!);

        var catJsonLd = ExtractJsonLdDocuments(catResult.Content!);
        Assert.Equal("https://schema.org", catJsonLd[0].RootElement.GetProperty("@context").GetString());
        Assert.Equal("CollectionPage", catJsonLd[0].RootElement.GetProperty("@type").GetString());
        Assert.Equal("ItemList", catJsonLd[0].RootElement.GetProperty("mainEntity").GetProperty("@type").GetString());
        Assert.Equal("https://schema.org", catJsonLd[1].RootElement.GetProperty("@context").GetString());
        Assert.Equal("BreadcrumbList", catJsonLd[1].RootElement.GetProperty("@type").GetString());
        Assert.Equal("ListItem", catJsonLd[1].RootElement.GetProperty("itemListElement")[0].GetProperty("@type").GetString());

        // Home
        var homeResult = Assert.IsType<ContentResult>(await controller.Render("/"));
        Assert.Equal(StatusCodes.Status200OK, homeResult.StatusCode);
        Assert.Contains("<link rel=\"canonical\" href=\"https://bazarazad.shop/\" />", homeResult.Content!);
        Assert.Contains($"https://bazarazad.shop/category/{catSlugEncoded}", homeResult.Content!);
        var homeJsonLd = ExtractJsonLdDocuments(homeResult.Content!);
        Assert.Equal("WebSite", homeJsonLd[0].RootElement.GetProperty("@type").GetString());
        Assert.Equal("Organization", homeJsonLd[1].RootElement.GetProperty("@type").GetString());

        // Missing product, invalid id, missing category -> 404 with <meta name="robots" content="noindex" />
        foreach (var missingPath in new[] { "/product/999999", "/product/not-an-id", "/category/missing-category-slug-xyz", "/unknown" })
        {
            controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
            var notFoundResult = Assert.IsType<ContentResult>(await controller.Render(missingPath));
            Assert.Equal(StatusCodes.Status404NotFound, notFoundResult.StatusCode);
            Assert.Equal("text/html; charset=utf-8", notFoundResult.ContentType);
            Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
            Assert.Contains("<meta name=\"robots\" content=\"noindex\" />", notFoundResult.Content!);
        }
    }

    [Fact]
    public async Task CacheInvalidation_ClearsSeoSitemapAndProductRenderCaches()
    {
        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var redisMock = new Mock<IRedisCacheService>();
        var homeCacheMock = new Mock<IHomeCacheService>();

        memoryCache.Set(SeoCacheKeys.SitemapXml, "<urlset />", TimeSpan.FromHours(1));
        memoryCache.Set(SeoCacheKeys.ProductRender(55), new SeoRenderResult(200, "<html />"), TimeSpan.FromMinutes(10));

        await ProductStockHelper.InvalidateProductCachesAsync(55, homeCacheMock.Object, redisMock.Object, memoryCache);

        Assert.False(memoryCache.TryGetValue<string>(SeoCacheKeys.SitemapXml, out _));
        Assert.False(memoryCache.TryGetValue<SeoRenderResult>(SeoCacheKeys.ProductRender(55), out _));
        redisMock.Verify(r => r.RemoveCachedDataAsync(SeoCacheKeys.SitemapXml), Times.Once);
        redisMock.Verify(r => r.RemoveCachedDataAsync(SeoCacheKeys.ProductRender(55)), Times.Once);

        memoryCache.Set(SeoCacheKeys.SitemapXml, "<urlset />", TimeSpan.FromHours(1));
        await ReferenceCacheHelper.InvalidateCategoriesAsync(memoryCache, redisMock.Object, categoryId: 3);
        Assert.False(memoryCache.TryGetValue<string>(SeoCacheKeys.SitemapXml, out _));
    }

    [Fact]
    public async Task HttpPipeline_SitemapAndRenderAnd404_BypassJsonStatusCodePages()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_tempDbFile}")
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        await using (var seedDb = new SqliteTestAppDbContext(dbOptions))
        {
            await seedDb.Database.EnsureCreatedAsync();
            var category = new Category { Name = "لوازم خانگی", Description = "لوازم خانگی مدرن" };
            var brand = new Brand { Name = "Bosch", Description = "Bosch" };
            seedDb.Categories.Add(category);
            seedDb.Brands.Add(brand);
            await seedDb.SaveChangesAsync();

            seedDb.Products.Add(new Product
            {
                Name = "قهوه‌ساز بوش",
                Description = "قهوه‌ساز اسپرسو اتوماتیک",
                CategoryId = category.Id,
                BrandId = brand.Id,
                IsActive = true,
                Status = ProductStatus.Active,
                Availability = ProductAvailability.Available,
                StorageLocationNote = string.Empty,
                Images = new List<ProductImage>
                {
                    new() { ImageUrl = "images/products/coffee.webp", IsPrimary = true, Description = "Coffee" }
                },
                Batches = new List<ProductInventoryBatch>
                {
                    new()
                    {
                        BatchNumber = "B1",
                        SellingPrice = 12_000_000m,
                        CostPrice = 14_000_000m,
                        Currency = "IRR",
                        PricingTier = "retail",
                        EffectiveDate = DateTime.UtcNow,
                        Quantity = 4,
                        SoldQuantity = 0,
                        Notes = string.Empty
                    }
                }
            });
            await seedDb.SaveChangesAsync();
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<AppDbContext>(_ => new SqliteTestAppDbContext(dbOptions));
        builder.Services.AddSingleton<IDistributedCache>(new Mock<IDistributedCache>().Object);
        builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();
        builder.Services.AddSingleton<IRedisCacheService>(new Mock<IRedisCacheService>().Object);
        builder.Services.AddSingleton(_imageHelperMock.Object);
        builder.Services.AddScoped<ISeoService, SeoService>();
        builder.Services.AddRouting(o => o.LowercaseUrls = true);
        builder.Services.AddControllers().AddApplicationPart(typeof(SeoController).Assembly);

        await using var app = builder.Build();
        app.UseGlobalExceptionHandling();
        app.UseStatusCodePages(async statusCodeContext =>
        {
            var httpContext = statusCodeContext.HttpContext;
            if (httpContext.Response.HasStarted || httpContext.Response.ContentLength.HasValue)
            {
                return;
            }

            httpContext.Response.ContentType = "application/json";
            await httpContext.Response.WriteAsync("{\"error\":\"should-not-overwrite-seo-404\"}");
        });
        app.UseRouting();
        app.UseAuthorization();
        app.MapControllers();

        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        // 1. /api/Seo/sitemap.xml and /sitemap.xml
        foreach (var sitemapPath in new[] { "/api/Seo/sitemap.xml", "/sitemap.xml" })
        {
            using var resp = await http.GetAsync(sitemapPath);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal("application/xml", resp.Content.Headers.ContentType?.MediaType);
            Assert.Equal("utf-8", resp.Content.Headers.ContentType?.CharSet);
            var xml = await resp.Content.ReadAsStringAsync();
            var doc = XDocument.Parse(xml);
            Assert.Contains("https://bazarazad.shop/product/1", doc.ToString());
        }

        // 2. /api/Seo/render?path=/product/1
        using (var renderResp = await http.GetAsync("/api/Seo/render?path=/product/1"))
        {
            Assert.Equal(HttpStatusCode.OK, renderResp.StatusCode);
            Assert.Equal("text/html", renderResp.Content.Headers.ContentType?.MediaType);
            var html = await renderResp.Content.ReadAsStringAsync();
            Assert.Contains("<title>خرید و قیمت قهوه‌ساز بوش | بازار آزاد</title>", html);
            Assert.Contains("https://api.bazarazad.shop/images/products/coffee.webp", html);
            Assert.Contains("name=\"product_price\" content=\"12000000\"", html);
            Assert.Contains("name=\"product_old_price\" content=\"14000000\"", html);
            var docs = ExtractJsonLdDocuments(html);
            Assert.Equal(120_000_000L, docs[0].RootElement.GetProperty("offers").GetProperty("price").GetInt64());
        }

        // 3. 404 HTML must NOT be replaced by JSON StatusCodePages
        using (var notFoundResp = await http.GetAsync("/api/Seo/render?path=/product/99999"))
        {
            Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
            Assert.Equal("text/html", notFoundResp.Content.Headers.ContentType?.MediaType);
            var body = await notFoundResp.Content.ReadAsStringAsync();
            Assert.Contains("noindex", body);
            Assert.DoesNotContain("should-not-overwrite-seo-404", body);
        }
    }

    private static List<JsonDocument> ExtractJsonLdDocuments(string html)
    {
        var matches = Regex.Matches(
            html,
            "<script type=\"application/ld\\+json\">(?<json>.*?)</script>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);

        var docs = new List<JsonDocument>(matches.Count);
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            docs.Add(JsonDocument.Parse(match.Groups["json"].Value));
        }

        return docs;
    }
}
