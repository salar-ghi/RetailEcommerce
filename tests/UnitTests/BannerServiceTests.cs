using System.Diagnostics;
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
using Xunit.Abstractions;

namespace UnitTests;

public class BannerServiceTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly BannerService _bannerService;
    private readonly Mock<IImageHelper> _mockImageHelper;
    private readonly ITestOutputHelper _output;

    public BannerServiceTests(ITestOutputHelper output)
    {
        _output = output;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);

        var mockCache = new Mock<IDistributedCache>();
        _unitOfWork = new UnitOfWork(_dbContext, mockCache.Object);

        var config = new TypeAdapterConfig();
        new BannerMappingProfile().Register(config);
        var mapper = new ServiceMapper(null!, config);

        _mockImageHelper = new Mock<IImageHelper>();

        _bannerService = new BannerService(_unitOfWork, mapper, _mockImageHelper.Object);
    }

    [Fact]
    public async Task UpdateAsync_RemovesUnusedPlacements_UsingDeleteRangeAsync()
    {
        // Arrange
        var banner = new Banner
        {
            Id = 1,
            Name = "Test Banner",
            Description = "Desc",
            IsActive = true
        };
        _dbContext.Banners.Add(banner);

        for (int i = 1; i <= 10; i++)
        {
            _dbContext.BannerPlacement.Add(new BannerPlacement
            {
                Id = i,
                Name = $"Placement {i}"
            });

            _dbContext.Set<BannerPlacementMap>().Add(new BannerPlacementMap
            {
                Id = i,
                BannerId = 1,
                PlacementId = i,
                IsDeleted = false
            });
        }
        await _dbContext.SaveChangesAsync();

        var updateDto = new UpdateBannerDto
        {
            Id = 1,
            Name = "Updated Banner",
            PlacementIds = new List<int> { 1, 2 } // Placements 3 to 10 should be removed
        };

        // Act
        var sw = Stopwatch.StartNew();
        await _bannerService.UpdateAsync(updateDto);
        sw.Stop();

        _output.WriteLine($"UpdateAsync took: {sw.ElapsedMilliseconds} ms ({sw.Elapsed.TotalMicroseconds} us)");

        // Assert
        var activeMaps = await _dbContext.Set<BannerPlacementMap>()
            .Where(m => m.BannerId == 1 && !m.IsDeleted)
            .ToListAsync();

        Assert.Equal(2, activeMaps.Count);
        Assert.Contains(activeMaps, m => m.PlacementId == 1);
        Assert.Contains(activeMaps, m => m.PlacementId == 2);
    }

    [Fact]
    public async Task CreateAsync_ThrowsKeyNotFoundException_WhenPlacementNotFound()
    {
        // Arrange
        var createDto = new CreateBannerDto
        {
            Name = "New Banner",
            PlacementIds = new List<int> { 999 } // Placement 999 does not exist
        };

        // Act & Assert
        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(() => _bannerService.CreateAsync(createDto));
        Assert.Equal("Some placements not found.", ex.Message);
    }

    [Fact]
    public async Task UpdateAsync_ThrowsKeyNotFoundException_WhenPlacementNotFound()
    {
        // Arrange
        var banner = new Banner
        {
            Id = 1,
            Name = "Test Banner",
            IsActive = true
        };
        _dbContext.Banners.Add(banner);
        await _dbContext.SaveChangesAsync();

        var updateDto = new UpdateBannerDto
        {
            Id = 1,
            Name = "Updated Banner",
            PlacementIds = new List<int> { 999 } // Placement 999 does not exist
        };

        // Act & Assert
        var ex = await Assert.ThrowsAsync<KeyNotFoundException>(() => _bannerService.UpdateAsync(updateDto));
        Assert.Equal("Some placements not found.", ex.Message);
    }

    [Fact]
    public async Task Repository_DeleteRangeAsync_RemovesAllSpecifiedEntities()
    {
        // Arrange
        var repository = new Repository<BannerPlacementMap, int>(_dbContext);
        var maps = new List<BannerPlacementMap>();
        for (int i = 100; i < 200; i++)
        {
            maps.Add(new BannerPlacementMap
            {
                Id = i,
                BannerId = 1,
                PlacementId = i
            });
        }
        _dbContext.Set<BannerPlacementMap>().AddRange(maps);
        await _dbContext.SaveChangesAsync();

        Assert.Equal(100, await _dbContext.Set<BannerPlacementMap>().CountAsync(m => m.Id >= 100));

        // Act
        var sw = Stopwatch.StartNew();
        await repository.DeleteRangeAsync(maps);
        await _dbContext.SaveChangesAsync();
        sw.Stop();

        _output.WriteLine($"DeleteRangeAsync for 100 entities took: {sw.ElapsedMilliseconds} ms ({sw.Elapsed.TotalMicroseconds} us)");

        // Assert
        Assert.Equal(0, await _dbContext.Set<BannerPlacementMap>().CountAsync(m => m.Id >= 100));
    }

    [Fact]
    public async Task CreateAsync_SavesDesktopAndMobileImages_AndReturnsBothInGetEndpoints()
    {
        // Arrange
        _dbContext.BannerPlacement.Add(new BannerPlacement
        {
            Id = 1,
            Name = "Home Top",
            Code = Domain.Enums.BannerPageCode.HOME_TOP
        });
        await _dbContext.SaveChangesAsync();

        const string desktopDataUrl = "data:image/png;base64,desktop_bytes";
        const string mobileDataUrl = "data:image/jfif;base64,mobile_bytes";
        const string savedDesktopPath = "images/banners/banner-desktop-111.webp";
        const string savedMobilePath = "images/banners/banner-mobile-222.webp";

        _mockImageHelper
            .Setup(x => x.SaveBase64Image(desktopDataUrl, "images/banners", "banner-desktop"))
            .ReturnsAsync(savedDesktopPath);
        _mockImageHelper
            .Setup(x => x.SaveBase64Image(mobileDataUrl, "images/banners", "banner-mobile"))
            .ReturnsAsync(savedMobilePath);

        var createDto = new CreateBannerDto
        {
            Name = "Hero Banner",
            ImageUrl = desktopDataUrl,
            MobileImageUrl = mobileDataUrl,
            IsActive = true,
            PlacementIds = new List<int> { 1 }
        };

        // Act
        var id = await _bannerService.CreateAsync(createDto);

        // Assert stored paths
        var stored = await _dbContext.Banners.FindAsync(id);
        Assert.NotNull(stored);
        Assert.Equal(savedDesktopPath, stored!.ImageUrl);
        Assert.Equal(savedMobilePath, stored.MobileImageUrl);

        // Assert all GET endpoints return clean relative paths (never Base64)
        var byId = await _bannerService.GetByIdAsync(id);
        Assert.Equal(savedDesktopPath, byId.ImageUrl);
        Assert.Equal(savedMobilePath, byId.MobileImageUrl);

        var all = (await _bannerService.GetAllAsync()).ToList();
        Assert.Single(all);
        Assert.Equal(savedDesktopPath, all[0].ImageUrl);
        Assert.Equal(savedMobilePath, all[0].MobileImageUrl);

        var active = (await _bannerService.GetActiveAsync()).ToList();
        Assert.Single(active);
        Assert.Equal(savedDesktopPath, active[0].ImageUrl);
        Assert.Equal(savedMobilePath, active[0].MobileImageUrl);

        var byPlacement = (await _bannerService.GetByPlacementAsync(Domain.Enums.BannerPageCode.HOME_TOP)).ToList();
        Assert.Single(byPlacement);
        Assert.Equal(savedDesktopPath, byPlacement[0].ImageUrl);
        Assert.Equal(savedMobilePath, byPlacement[0].MobileImageUrl);

        _mockImageHelper.Verify(x => x.GetImageBase64(It.IsAny<string>()), Times.Never);
        _mockImageHelper.Verify(x => x.GetImagesBase64Async(It.IsAny<IEnumerable<string>>()), Times.Never);
    }

    [Fact]
    public async Task CreateAndUpdateAsync_AcceptsPreUploadedRelativePaths_FromMultipartUpload()
    {
        // Arrange
        _dbContext.BannerPlacement.Add(new BannerPlacement
        {
            Id = 1,
            Name = "Home Top",
            Code = Domain.Enums.BannerPageCode.HOME_TOP
        });
        await _dbContext.SaveChangesAsync();

        const string initialDesktop = "images/banners/banner-desktop-1.webp";
        const string initialMobile = "images/banners/banner-mobile-1.webp";
        const string updatedDesktop = "images/banners/banner-desktop-2.webp";
        const string updatedMobile = "images/banners/banner-mobile-2.webp";

        var id = await _bannerService.CreateAsync(new CreateBannerDto
        {
            Name = "Multipart Banner",
            ImageUrl = initialDesktop,
            MobileImageUrl = initialMobile,
            IsActive = true,
            PlacementIds = new List<int> { 1 }
        });

        var created = await _dbContext.Banners.FindAsync(id);
        Assert.Equal(initialDesktop, created!.ImageUrl);
        Assert.Equal(initialMobile, created.MobileImageUrl);

        // Act: update with new pre-uploaded relative paths
        await _bannerService.UpdateAsync(new UpdateBannerDto
        {
            Id = id,
            Name = "Multipart Banner Updated",
            ImageUrl = updatedDesktop,
            MobileImageUrl = updatedMobile,
            IsActive = true
        });

        var updated = await _dbContext.Banners.FindAsync(id);
        Assert.Equal(updatedDesktop, updated!.ImageUrl);
        Assert.Equal(updatedMobile, updated.MobileImageUrl);

        _mockImageHelper.Verify(x => x.SaveBase64Image(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        _mockImageHelper.Verify(x => x.DeleteImageAsync(initialDesktop), Times.Once);
        _mockImageHelper.Verify(x => x.DeleteImageAsync(initialMobile), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_WithoutMobileImage_StoresNullMobileImageUrl()
    {
        // Arrange
        _dbContext.BannerPlacement.Add(new BannerPlacement
        {
            Id = 1,
            Name = "Home Top",
            Code = Domain.Enums.BannerPageCode.HOME_TOP
        });
        await _dbContext.SaveChangesAsync();

        _mockImageHelper
            .Setup(x => x.SaveBase64Image("data:image/png;base64,desktop", "images/banners", "banner-desktop"))
            .ReturnsAsync("images/banners/banner-desktop-111.webp");

        var createDto = new CreateBannerDto
        {
            Name = "Desktop Only Banner",
            ImageUrl = "data:image/png;base64,desktop",
            MobileImageUrl = null,
            IsActive = true,
            PlacementIds = new List<int> { 1 }
        };

        // Act
        var id = await _bannerService.CreateAsync(createDto);

        // Assert
        var stored = await _dbContext.Banners.FindAsync(id);
        Assert.NotNull(stored);
        Assert.Equal("images/banners/banner-desktop-111.webp", stored!.ImageUrl);
        Assert.Null(stored.MobileImageUrl);
        _mockImageHelper.Verify(
            x => x.SaveBase64Image(It.IsAny<string>(), "images/banners", "banner-mobile"),
            Times.Never);
    }

    [Fact]
    public async Task UpdateAsync_ReplacesAndClearsMobileImage_AndDeletesUnusedFilesSafely()
    {
        // Arrange
        const string oldDesktop = "images/banners/banner-desktop-old.webp";
        const string oldMobile = "images/banners/banner-mobile-old.webp";
        const string newMobile = "images/banners/banner-mobile-new.webp";
        const string newMobileDataUrl = "data:application/octet-stream;base64,new_jfif_mobile";

        _dbContext.Banners.Add(new Banner
        {
            Id = 1,
            Name = "Banner 1",
            ImageUrl = oldDesktop,
            MobileImageUrl = oldMobile,
            IsActive = true
        });
        await _dbContext.SaveChangesAsync();

        _mockImageHelper
            .Setup(x => x.SaveBase64ImageIfChanged(newMobileDataUrl, oldMobile, "images/banners", "banner-mobile"))
            .ReturnsAsync(newMobile);

        // Act 1: replace mobile image with a data:application/octet-stream payload (e.g. .jfif)
        await _bannerService.UpdateAsync(new UpdateBannerDto
        {
            Id = 1,
            Name = "Banner 1 Updated",
            MobileImageUrl = newMobileDataUrl
        });

        var afterReplace = await _dbContext.Banners.FindAsync(1);
        Assert.Equal(oldDesktop, afterReplace!.ImageUrl);
        Assert.Equal(newMobile, afterReplace.MobileImageUrl);
        _mockImageHelper.Verify(x => x.DeleteImageAsync(oldMobile), Times.Once);

        // Act 2: clear mobile image
        await _bannerService.UpdateAsync(new UpdateBannerDto
        {
            Id = 1,
            Name = "Banner 1 Cleared Mobile",
            MobileImageUrl = null
        });

        var afterClear = await _dbContext.Banners.FindAsync(1);
        Assert.Equal(oldDesktop, afterClear!.ImageUrl);
        Assert.Null(afterClear.MobileImageUrl);
        _mockImageHelper.Verify(x => x.DeleteImageAsync(newMobile), Times.Once);
    }

    [Fact]
    public async Task UpdateAsync_DoesNotDeleteReplacedImage_WhenUsedByAnotherBannerMobileImage()
    {
        // Arrange
        const string sharedImage = "images/banners/banner-shared.webp";
        const string replacementDesktop = "images/banners/banner-desktop-new.webp";

        _dbContext.Banners.AddRange(
            new Banner
            {
                Id = 1,
                Name = "Banner 1",
                ImageUrl = sharedImage,
                IsActive = true
            },
            new Banner
            {
                Id = 2,
                Name = "Banner 2",
                ImageUrl = "images/banners/other.webp",
                MobileImageUrl = sharedImage,
                IsActive = true
            });
        await _dbContext.SaveChangesAsync();

        _mockImageHelper
            .Setup(x => x.SaveBase64ImageIfChanged("data:image/png;base64,new", sharedImage, "images/banners", "banner-desktop"))
            .ReturnsAsync(replacementDesktop);

        // Act
        await _bannerService.UpdateAsync(new UpdateBannerDto
        {
            Id = 1,
            Name = "Banner 1",
            ImageUrl = "data:image/png;base64,new"
        });

        // Assert
        _mockImageHelper.Verify(x => x.DeleteImageAsync(sharedImage), Times.Never);
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
