using Application.Configuration;
using Application.DTOs;
using Application.Helper;
using Application.Interfaces;
using Application.Services;
using Domain.Entities;
using Infrastructure.Data;
using Infrastructure.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Moq;
using Presentation.Controllers;
using Xunit;

namespace UnitTests;

public class BasketServiceTests : IDisposable
{
    private readonly AppDbContext _dbContext;
    private readonly UnitOfWork _unitOfWork;
    private readonly Mock<IRedisCacheService> _mockCache;
    private readonly Dictionary<string, BasketDto> _redisStore;
    private readonly BasketService _basketService;

    public BasketServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _dbContext = new AppDbContext(options);
        _unitOfWork = new UnitOfWork(_dbContext, new Mock<IDistributedCache>().Object);
        _redisStore = new Dictionary<string, BasketDto>(StringComparer.Ordinal);
        _mockCache = new Mock<IRedisCacheService>();

        _mockCache
            .Setup(c => c.GetCachedDataAsync<BasketDto>(It.IsAny<string>()))
            .ReturnsAsync((string key) => _redisStore.TryGetValue(key, out var val) ? val : null!);
        _mockCache
            .Setup(c => c.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<BasketDto>(), It.IsAny<TimeSpan>()))
            .Callback<string, BasketDto, TimeSpan>((key, val, _) => _redisStore[key] = val)
            .Returns(Task.CompletedTask);
        _mockCache
            .Setup(c => c.RemoveCachedDataAsync(It.IsAny<string>()))
            .Callback<string>(key => _redisStore.Remove(key))
            .Returns(Task.CompletedTask);

        _basketService = new BasketService(_unitOfWork, _mockCache.Object);
    }

    [Fact]
    public async Task AddItemToBasketAsync_ThrowsKeyNotFoundException_WhenProductNotFound()
    {
        const string ownerId = "user-missing-prod";
        const long productId = 999L;

        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _basketService.AddItemToBasketAsync(ownerId, productId, 2));

        Assert.Equal($"Product with ID {productId} was not found.", exception.Message);
        _mockCache.Verify(c => c.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<BasketDto>(), It.IsAny<TimeSpan>()), Times.Never);
        Assert.Empty(_dbContext.Baskets);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AddItemToBasketAsync_ThrowsArgumentException_WhenOwnerIdIsInvalid(string? invalidOwnerId)
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => _basketService.AddItemToBasketAsync(invalidOwnerId!, 1L, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-10)]
    public async Task AddItemToBasketAsync_ThrowsArgumentOutOfRangeException_WhenQuantityIsZeroOrNegative(int invalidQuantity)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => _basketService.AddItemToBasketAsync("user-123", 1L, invalidQuantity));
    }

    [Fact]
    public async Task AddItemToBasketAsync_PersistsToSqlAndWritesThroughToRedis()
    {
        const string ownerId = "user-add-1";
        var product = await SeedProductAsync(1L, "Test Product", 25.50m, "uploads/products/p1.webp");

        var result = await _basketService.AddItemToBasketAsync(ownerId, product.Id, 2);

        Assert.NotNull(result);
        Assert.Single(result.Items);
        var item = result.Items[0];
        Assert.Equal(product.Id, item.ProductId);
        Assert.Equal("Test Product", item.ProductName);
        Assert.Equal(2, item.Quantity);
        Assert.Equal(25.50m, item.UnitPrice);
        Assert.Equal("uploads/products/p1.webp", item.CoverImage);
        Assert.Equal("uploads/products/p1.webp", item.imageUrl);
        Assert.Equal(2, result.TotalItems);
        Assert.Equal(51.00m, result.TotalPrice);

        var sqlBasket = await _dbContext.Baskets.AsNoTracking().Include(b => b.Items).SingleAsync(b => b.OwnerId == ownerId);
        Assert.Single(sqlBasket.Items);
        Assert.Equal(2, sqlBasket.Items.First().Quantity);
        Assert.Equal(25.50m, sqlBasket.Items.First().UnitPriceSnapshot);

        Assert.True(_redisStore.ContainsKey($"basket:{ownerId}"));
        _mockCache.Verify(c => c.SetCachedDataAsync($"basket:{ownerId}", It.IsAny<BasketDto>(), It.IsAny<TimeSpan>()), Times.Once);
    }

    [Fact]
    public async Task AddItemToBasketAsync_UpdatesQuantity_WhenItemAlreadyInBasket()
    {
        const string ownerId = "user-add-repeat";
        await SeedProductAsync(2L, "Updated Product Name", 10.00m, "uploads/products/p2.webp");

        await _basketService.AddItemToBasketAsync(ownerId, 2L, 2);
        var result = await _basketService.AddItemToBasketAsync(ownerId, 2L, 3);

        Assert.Single(result.Items);
        Assert.Equal(5, result.Items[0].Quantity);
        Assert.Equal("Updated Product Name", result.Items[0].ProductName);
        Assert.Equal(5, result.TotalItems);
        Assert.Equal(50.00m, result.TotalPrice);

        var sqlItems = await _dbContext.BasketItems.AsNoTracking().Where(i => i.ProductId == 2L).ToListAsync();
        Assert.Single(sqlItems);
        Assert.Equal(5, sqlItems[0].Quantity);
    }

    [Fact]
    public async Task UpdateItemQuantityAsync_ThrowsKeyNotFoundException_WhenItemNotInBasket()
    {
        const string ownerId = "user-upd-missing";
        await SeedProductAsync(3L, "Existing", 10m);
        await _basketService.AddItemToBasketAsync(ownerId, 3L, 1);

        var exception = await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _basketService.UpdateItemQuantityAsync(ownerId, 99L, 5));

        Assert.Equal("Item with Product ID 99 was not found.", exception.Message);
    }

    [Fact]
    public async Task UpdateItemQuantityAsync_RemovesItem_WhenQuantityIsZero()
    {
        const string ownerId = "user-upd-zero";
        await SeedProductAsync(4L, "Removable", 15m);
        await _basketService.AddItemToBasketAsync(ownerId, 4L, 2);

        var result = await _basketService.UpdateItemQuantityAsync(ownerId, 4L, 0);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalItems);
        Assert.Equal(0m, result.TotalPrice);
        Assert.Empty(await _dbContext.BasketItems.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task RemoveItemAndClearBasket_UpdateSqlAndInvalidateRedis()
    {
        const string ownerId = "user-clear-1";
        await SeedProductAsync(5L, "Item A", 10m);
        await SeedProductAsync(6L, "Item B", 20m);
        await _basketService.AddItemToBasketAsync(ownerId, 5L, 1);
        await _basketService.AddItemToBasketAsync(ownerId, 6L, 2);

        var afterRemove = await _basketService.RemoveItemFromBasketAsync(ownerId, 5L);
        Assert.Single(afterRemove.Items);
        Assert.Equal(6L, afterRemove.Items[0].ProductId);
        Assert.Equal(40m, afterRemove.TotalPrice);

        await _basketService.ClearBasketAsync(ownerId);
        Assert.Empty(await _dbContext.Baskets.AsNoTracking().Where(b => b.OwnerId == ownerId).ToListAsync());
        Assert.False(_redisStore.ContainsKey($"basket:{ownerId}"));
    }

    [Fact]
    public async Task GetBasketAsync_SurvivesRedisFailureAndCacheEviction_AndRepopulatesRedis()
    {
        const string ownerId = "user-redis-down";
        await SeedProductAsync(10L, "Durable Item", 100m, "uploads/products/durable.webp");
        await _basketService.AddItemToBasketAsync(ownerId, 10L, 3);

        // 1. Simulate Redis outage (read + write throw TimeoutException)
        var failingCache = new Mock<IRedisCacheService>();
        failingCache.Setup(c => c.GetCachedDataAsync<BasketDto>(It.IsAny<string>()))
            .ThrowsAsync(new TimeoutException("Redis read timed out"));
        failingCache.Setup(c => c.SetCachedDataAsync(It.IsAny<string>(), It.IsAny<BasketDto>(), It.IsAny<TimeSpan>()))
            .ThrowsAsync(new TimeoutException("Redis write timed out"));
        var resilientService = new BasketService(_unitOfWork, failingCache.Object);

        var duringOutage = await resilientService.GetBasketAsync(ownerId);
        Assert.Single(duringOutage.Items);
        Assert.Equal(10L, duringOutage.Items[0].ProductId);
        Assert.Equal(3, duringOutage.Items[0].Quantity);
        Assert.Equal(300m, duringOutage.TotalPrice);

        // Mutations also commit to SQL even when Redis write-through throws
        var afterMutationDuringOutage = await resilientService.AddItemToBasketAsync(ownerId, 10L, 2);
        Assert.Equal(5, afterMutationDuringOutage.TotalItems);
        Assert.Equal(500m, afterMutationDuringOutage.TotalPrice);

        // 2. Simulate Redis restart (cache completely cleared, no errors)
        _redisStore.Clear();
        var afterFlush = await _basketService.GetBasketAsync(ownerId);
        Assert.Single(afterFlush.Items);
        Assert.Equal(5, afterFlush.TotalItems);
        Assert.Equal(500m, afterFlush.TotalPrice);
        Assert.True(_redisStore.ContainsKey($"basket:{ownerId}"));
        Assert.Equal(5, _redisStore[$"basket:{ownerId}"].TotalItems);
    }

    [Fact]
    public async Task MergeGuestBasketAsync_SumsDuplicates_PreservesUniqueItems_DeletesGuest_AndUpdatesUserRedis()
    {
        const string guestId = "guest-merge-1";
        const string userId = "user-merge-1";

        await SeedProductAsync(20L, "Shared Item", 50m, "uploads/products/shared.webp");
        await SeedProductAsync(21L, "Guest Only", 30m, "uploads/products/guest.webp");
        await SeedProductAsync(22L, "User Only", 70m, "uploads/products/user.webp");

        await _basketService.AddItemToBasketAsync(guestId, 20L, 2);
        await _basketService.AddItemToBasketAsync(guestId, 21L, 1);
        await _basketService.AddItemToBasketAsync(userId, 20L, 3);
        await _basketService.AddItemToBasketAsync(userId, 22L, 1);

        var merged = await _basketService.MergeGuestBasketAsync(guestId, userId);

        Assert.Equal(userId, merged.UserId);
        Assert.Equal(3, merged.Items.Count);
        Assert.Equal(5, merged.Items.Single(i => i.ProductId == 20L).Quantity);
        Assert.Equal(1, merged.Items.Single(i => i.ProductId == 21L).Quantity);
        Assert.Equal(1, merged.Items.Single(i => i.ProductId == 22L).Quantity);
        Assert.Equal(7, merged.TotalItems);
        Assert.Equal(5 * 50m + 1 * 30m + 1 * 70m, merged.TotalPrice);

        // Guest basket deleted from SQL and Redis
        Assert.Null(await _dbContext.Baskets.AsNoTracking().FirstOrDefaultAsync(b => b.OwnerId == guestId));
        Assert.False(_redisStore.ContainsKey($"basket:{guestId}"));

        // User Redis entry updated with merged basket
        Assert.True(_redisStore.ContainsKey($"basket:{userId}"));
        Assert.Equal(7, _redisStore[$"basket:{userId}"].TotalItems);
    }

    [Fact]
    public async Task MergeGuestBasketAsync_WhenUserHasNoBasket_MovesGuestItemsAndDeletesGuest()
    {
        const string guestId = "guest-move-1";
        const string userId = "user-new-1";

        await SeedProductAsync(30L, "Moved Item", 40m);
        await _basketService.AddItemToBasketAsync(guestId, 30L, 4);

        var merged = await _basketService.MergeGuestBasketAsync(guestId, userId);

        Assert.Single(merged.Items);
        Assert.Equal(4, merged.Items[0].Quantity);
        Assert.Equal(160m, merged.TotalPrice);
        Assert.Null(await _dbContext.Baskets.AsNoTracking().FirstOrDefaultAsync(b => b.OwnerId == guestId));
        Assert.False(_redisStore.ContainsKey($"basket:{guestId}"));
        Assert.True(_redisStore.ContainsKey($"basket:{userId}"));
    }

    [Fact]
    public async Task MergeGuestBasketAsync_WhenGuestEqualsUser_DoesNotDeleteBasket()
    {
        const string ownerId = "same-owner-1";
        await SeedProductAsync(31L, "Keep Item", 25m);
        await _basketService.AddItemToBasketAsync(ownerId, 31L, 2);

        var result = await _basketService.MergeGuestBasketAsync(ownerId, ownerId);

        Assert.Single(result.Items);
        Assert.Equal(2, result.TotalItems);
        Assert.NotNull(await _dbContext.Baskets.AsNoTracking().FirstOrDefaultAsync(b => b.OwnerId == ownerId));
    }

    [Fact]
    public async Task BasketController_MergeBasket_EnforcesOwnershipAndReturnsMergedBasket()
    {
        const string guestId = "guest-ctrl-1";
        const string currentUserId = "user-ctrl-1";

        await SeedProductAsync(40L, "Controller Merge Item", 60m, "uploads/products/ctrl.webp");
        await _basketService.AddItemToBasketAsync(guestId, 40L, 2);

        var currentUserMock = new Mock<ICurrentUserService>();
        currentUserMock.Setup(u => u.UserId).Returns(currentUserId);
        var imageHelperMock = new Mock<IImageHelper>();
        imageHelperMock.Setup(h => h.NormalizeMediaPath(It.IsAny<string?>())).Returns<string?>(p => p);
        imageHelperMock.Setup(h => h.GetThumbnailUrl(It.IsAny<string?>())).Returns<string?>(p => p);

        var controller = new BasketController(_basketService, currentUserMock.Object, imageHelperMock.Object);

        // Missing fields -> 400
        Assert.IsType<BadRequestObjectResult>(
            (await controller.MergeBasket(new MergeBasketRequest { GuestId = "", UserId = currentUserId })).Result);

        // Mismatched userId -> 403 Forbid
        Assert.IsType<ForbidResult>(
            (await controller.MergeBasket(new MergeBasketRequest { GuestId = guestId, UserId = "other-user" })).Result);

        // Matching userId -> 200 OK with merged basket
        var okResult = Assert.IsType<OkObjectResult>(
            (await controller.MergeBasket(new MergeBasketRequest { GuestId = guestId, UserId = currentUserId })).Result);
        var dto = Assert.IsType<BasketDto>(okResult.Value);
        Assert.Equal(currentUserId, dto.UserId);
        Assert.Equal(2, dto.TotalItems);
        Assert.Equal(120m, dto.TotalPrice);
    }

    private async Task<Product> SeedProductAsync(long id, string name, decimal price, string? imageUrl = null)
    {
        var product = new Product
        {
            Id = id,
            Name = name,
            Description = "Desc",
            StorageLocationNote = "",
            CategoryId = 1,
            BrandId = 1,
            IsActive = true,
            Batches = new List<ProductInventoryBatch>
            {
                new()
                {
                    BatchNumber = $"B-{id}",
                    SellingPrice = price,
                    CostPrice = price / 2,
                    Currency = "IRR",
                    PricingTier = "retail",
                    EffectiveDate = DateTime.UtcNow,
                    Quantity = 20,
                    SoldQuantity = 0,
                    Notes = ""
                }
            },
            Images = imageUrl is null
                ? new List<ProductImage>()
                : new List<ProductImage>
                {
                    new() { ImageUrl = imageUrl, IsPrimary = true, Description = "primary" }
                }
        };

        _dbContext.Products.Add(product);
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();
        return product;
    }

    public void Dispose()
    {
        _dbContext.Database.EnsureDeleted();
        _dbContext.Dispose();
    }
}
