using Application.DTOs;
using Application.Mapping;
using Application.Services;
using Domain.Entities;
using Infrastructure.Caching;
using Infrastructure.Data;
using Infrastructure.Persistence;
using Infrastructure.Repositories;
using Infrastructure.Services;
using Mapster;
using MapsterMapper;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SkiaSharp;
using Xunit;

namespace UnitTests;

public class MediaAndHomeCacheTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _webRootDir;
    private readonly AppDbContext _dbContext;
    private readonly ImageHelper _imageHelper;

    public MediaAndHomeCacheTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        _webRootDir = Path.Combine(_tempDir, "wwwroot");
        Directory.CreateDirectory(_webRootDir);

        var mockEnv = new Mock<IWebHostEnvironment>();
        mockEnv.Setup(e => e.ContentRootPath).Returns(_tempDir);
        mockEnv.Setup(e => e.WebRootPath).Returns(_webRootDir);

        _imageHelper = new ImageHelper(mockEnv.Object);

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        _dbContext = new AppDbContext(options);
    }

    [Fact]
    public void HomeCacheService_SeparatesDesktopAndMobileKeys_AndInvalidatesBoth()
    {
        using var memoryCache = new MemoryCache(new MemoryCacheOptions());
        var cacheService = new HomeCacheService(memoryCache);

        Assert.Equal("desktop", cacheService.NormalizeDevice(null));
        Assert.Equal("desktop", cacheService.NormalizeDevice("desktop"));
        Assert.Equal("mobile", cacheService.NormalizeDevice("MOBILE"));
        Assert.Equal("home:index:desktop", cacheService.GetCacheKey("desktop"));
        Assert.Equal("home:index:mobile", cacheService.GetCacheKey("mobile"));

        cacheService.Set("desktop", "desktop-payload");
        cacheService.Set("mobile", "mobile-payload");

        Assert.True(cacheService.TryGet<string>("desktop", out var desktopValue));
        Assert.Equal("desktop-payload", desktopValue);

        Assert.True(cacheService.TryGet<string>("mobile", out var mobileValue));
        Assert.Equal("mobile-payload", mobileValue);

        cacheService.Invalidate();

        Assert.False(cacheService.TryGet<string>("desktop", out _));
        Assert.False(cacheService.TryGet<string>("mobile", out _));
    }

    [Fact]
    public async Task MediaStorageMigrationService_MigratesLegacyDiskFilesAndDatabaseBase64BlobsToWebp()
    {
        // Arrange: create a legacy file under <ContentRoot>/images/products/
        var legacyProductDir = Path.Combine(_tempDir, "images", "products");
        Directory.CreateDirectory(legacyProductDir);
        var legacyJpegBytes = CreateColoredPngBytes(600, 600, SKColors.CornflowerBlue);
        var legacyWebpPath = Path.Combine(legacyProductDir, "legacy-item.webp");
        using (var bmp = SKBitmap.Decode(legacyJpegBytes))
        using (var pix = bmp.PeekPixels())
        using (var encoded = SKWebpEncoder.Encode(pix, new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, 75f)))
        {
            await File.WriteAllBytesAsync(legacyWebpPath, encoded.ToArray());
        }

        // Seed DB with Base64 blobs across Banners, Categories, Brands, ProductImages, and ProductContentBlocks
        var pngDataUrl = $"data:image/png;base64,{Convert.ToBase64String(CreateColoredPngBytes(800, 400, SKColors.DarkOrange))}";
        var mobilePngDataUrl = $"data:image/png;base64,{Convert.ToBase64String(CreateColoredPngBytes(500, 500, SKColors.MediumSeaGreen))}";
        var rawBase64Png = Convert.ToBase64String(CreateColoredPngBytes(200, 200, SKColors.SlateBlue));

        _dbContext.Banners.Add(new Banner
        {
            Id = 1,
            Name = "Legacy Banner",
            ImageUrl = pngDataUrl,
            MobileImageUrl = mobilePngDataUrl,
            IsActive = true
        });
        _dbContext.Categories.Add(new Category
        {
            Id = 1,
            Name = "Legacy Category",
            Description = "Desc",
            ImageUrl = rawBase64Png
        });
        _dbContext.Brands.Add(new Brand
        {
            Id = 1,
            Name = "Legacy Brand",
            Description = "Desc",
            ImageUrl = pngDataUrl
        });
        _dbContext.Products.Add(new Product
        {
            Id = 1,
            Name = "Legacy Product",
            Description = "Desc",
            CategoryId = 1,
            BrandId = 1,
            IsActive = true,
            StorageLocationNote = "",
            Images = new List<ProductImage>
            {
                new() { Id = 1, ImageUrl = pngDataUrl, IsPrimary = true },
                new() { Id = 2, ImageUrl = "images/products/legacy-item.webp", IsPrimary = false }
            },
            ContentBlocks = new List<ProductContentBlock>
            {
                new() { Id = 1, Type = "image", ImageUrl = pngDataUrl, SortOrder = 0 }
            }
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();

        var mockEnv = new Mock<IWebHostEnvironment>();
        mockEnv.Setup(e => e.ContentRootPath).Returns(_tempDir);
        mockEnv.Setup(e => e.WebRootPath).Returns(_webRootDir);

        var migrationService = new MediaStorageMigrationService(
            _dbContext,
            _imageHelper,
            mockEnv.Object,
            NullLogger<MediaStorageMigrationService>.Instance);

        // Act
        var report = await migrationService.MigrateAsync();

        // Assert first run migrated everything
        Assert.Equal(1, report.LegacyFilesCopied);
        Assert.True(report.DatabaseRecordsConverted >= 6);
        Assert.True(report.ThumbnailsGenerated >= 1);

        Assert.True(File.Exists(Path.Combine(_webRootDir, "images", "products", "legacy-item.webp")));
        Assert.True(File.Exists(Path.Combine(_webRootDir, "images", "products", "legacy-item_thumb.webp")));

        var migratedBanner = await _dbContext.Banners.AsNoTracking().FirstAsync(b => b.Id == 1);
        Assert.StartsWith("images/banners/banner-desktop-", migratedBanner.ImageUrl);
        Assert.EndsWith(".webp", migratedBanner.ImageUrl);
        Assert.StartsWith("images/banners/banner-mobile-", migratedBanner.MobileImageUrl);
        Assert.EndsWith(".webp", migratedBanner.MobileImageUrl);
        Assert.True(File.Exists(Path.Combine(_webRootDir, migratedBanner.ImageUrl)));
        Assert.True(File.Exists(Path.Combine(_webRootDir, migratedBanner.MobileImageUrl!)));

        var migratedCategory = await _dbContext.Categories.AsNoTracking().FirstAsync(c => c.Id == 1);
        Assert.StartsWith("images/categories/category-", migratedCategory.ImageUrl);
        Assert.EndsWith(".webp", migratedCategory.ImageUrl);

        var migratedBrand = await _dbContext.Brands.AsNoTracking().FirstAsync(b => b.Id == 1);
        Assert.StartsWith("images/brands/brand-", migratedBrand.ImageUrl);
        Assert.EndsWith(".webp", migratedBrand.ImageUrl);

        var migratedProductImage = await _dbContext.ProductImages.AsNoTracking().FirstAsync(i => i.Id == 1);
        Assert.StartsWith("images/products/product-", migratedProductImage.ImageUrl);
        Assert.EndsWith(".webp", migratedProductImage.ImageUrl);
        Assert.EndsWith("_thumb.webp", _imageHelper.GetThumbnailUrl(migratedProductImage.ImageUrl));

        var migratedBlock = await _dbContext.ProductContentBlocks.AsNoTracking().FirstAsync(b => b.Id == 1);
        Assert.StartsWith("images/products/introduction/product-introduction-", migratedBlock.ImageUrl);
        Assert.EndsWith(".webp", migratedBlock.ImageUrl);

        // Act 2: verify idempotency on second startup run
        var secondRun = await migrationService.MigrateAsync();
        Assert.Equal(0, secondRun.LegacyFilesCopied);
        Assert.Equal(0, secondRun.DatabaseRecordsConverted);
        Assert.Equal(0, secondRun.ThumbnailsGenerated);
    }

    [Fact]
    public async Task BrandService_AcceptsPreUploadedRelativePaths_AndNeverReturnsBase64()
    {
        var mockCache = new Mock<IDistributedCache>();
        var unitOfWork = new UnitOfWork(_dbContext, mockCache.Object);
        var config = new TypeAdapterConfig();
        new BrandMappingProfile().Register(config);
        var mapper = new ServiceMapper(null!, config);
        var brandService = new BrandService(unitOfWork, mapper, _imageHelper);

        await brandService.AddBrandAsync(new BrandDto
        {
            Name = "Apple",
            Description = "Tech",
            Logo = "/images/brands/brand-apple.webp"
        });

        var allBrands = (await brandService.GetAllBrandsAsync()).ToList();
        Assert.Single(allBrands);
        Assert.Equal("images/brands/brand-apple.webp", allBrands[0].Logo);
        Assert.DoesNotContain("data:", allBrands[0].Logo ?? string.Empty);
    }

    private static byte[] CreateColoredPngBytes(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();

        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }
}
