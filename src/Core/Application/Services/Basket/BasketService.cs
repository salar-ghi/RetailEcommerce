using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Application.Services;

/// <summary>
/// Durable SQL-backed basket service with Redis as a write-through cache.
/// SQL Server is the authoritative store; Redis errors or evictions fall back
/// cleanly to SQL Server without losing basket state.
/// </summary>
public sealed class BasketService : IBasketService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(1);
    private static readonly TimeSpan SqlBasketLifetime = TimeSpan.FromDays(30);
    private const string BasketKeyPrefix = "basket:";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> BasketLocks = new(StringComparer.Ordinal);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IRedisCacheService _cache;
    private readonly ILogger<BasketService>? _logger;

    public BasketService(
        IUnitOfWork unitOfWork,
        IRedisCacheService cache,
        ILogger<BasketService>? logger = null)
    {
        _unitOfWork = unitOfWork;
        _cache = cache;
        _logger = logger;
    }

    public async Task<BasketDto> GetBasketAsync(string ownerId)
    {
        ValidateOwnerId(ownerId);
        ownerId = ownerId.Trim();

        return await WithBasketLockAsync(ownerId, async () =>
        {
            var cached = await GetCachedBasketSafeAsync(ownerId);
            if (cached is not null)
            {
                if (PopulateClientImages(cached))
                {
                    await SetCachedBasketSafeAsync(ownerId, cached);
                }

                return cached;
            }

            var sqlBasket = await _unitOfWork.Baskets.GetByOwnerIdWithItemsAsync(ownerId);
            if (sqlBasket is null)
            {
                return CreateEmptyBasketDto(ownerId);
            }

            if (sqlBasket.ExpiresAt <= DateTime.UtcNow)
            {
                var expiredTracked = await _unitOfWork.Baskets.GetByOwnerIdForUpdateAsync(ownerId);
                if (expiredTracked is not null)
                {
                    await _unitOfWork.Baskets.DeleteAsync(expiredTracked);
                    await _unitOfWork.SaveChangesAsync();
                }

                await RemoveCachedBasketSafeAsync(ownerId);
                return CreateEmptyBasketDto(ownerId);
            }

            var dto = MapToDto(sqlBasket);
            await SetCachedBasketSafeAsync(ownerId, dto);
            return dto;
        });
    }

    public async Task<BasketDto> AddItemToBasketAsync(string ownerId, long productId, int quantity)
    {
        ValidateOwnerId(ownerId);
        ownerId = ownerId.Trim();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);

        var product = await _unitOfWork.Products.GetByIdAsync(productId, query => query
            .Include(p => p.Batches)
            .Include(p => p.Stocks)
            .Include(p => p.Images));

        if (product is null || product.IsDeleted)
            throw new KeyNotFoundException($"Product with ID {productId} was not found.");

        var (hasTrackedInventory, availableStock) = ValidateProductAvailableForBasket(product);
        if (hasTrackedInventory && quantity > availableStock)
            throw new InvalidOperationException($"موجودی کافی برای این محصول وجود ندارد (حداکثر موجودی قابل سفارش: {availableStock}).");

        var unitPrice = ProductPricingCalculator.ResolveDisplayPrice(product);

        return await WithBasketLockAsync(ownerId, async () =>
        {
            var now = DateTime.UtcNow;
            var basket = await _unitOfWork.Baskets.GetByOwnerIdForUpdateIncludingDeletedAsync(ownerId);
            if (basket is null)
            {
                basket = new Basket
                {
                    OwnerId = ownerId,
                    CreatedTime = now,
                    ModifiedTime = now,
                    ExpiresAt = now.Add(SqlBasketLifetime)
                };
                await _unitOfWork.Baskets.AddAsync(basket);
            }
            else if (basket.IsDeleted)
            {
                basket.IsDeleted = false;
                basket.ModifiedTime = now;
                basket.ExpiresAt = now.Add(SqlBasketLifetime);
                ReactivateOrClearDeletedBasketItems(basket, productId, quantity, unitPrice, now);
                await _unitOfWork.SaveChangesAsync();

                var reactivatedDto = await LoadHydratedBasketDtoAsync(ownerId);
                await SetCachedBasketSafeAsync(ownerId, reactivatedDto);
                return reactivatedDto;
            }
            else
            {
                basket.ModifiedTime = now;
                basket.ExpiresAt = now.Add(SqlBasketLifetime);
            }

            var item = basket.Items.FirstOrDefault(existing => existing.ProductId == productId && !existing.IsDeleted);
            if (item is null)
            {
                var deletedItem = basket.Items.FirstOrDefault(existing => existing.ProductId == productId && existing.IsDeleted);
                if (deletedItem is not null)
                {
                    deletedItem.IsDeleted = false;
                    deletedItem.Quantity = quantity;
                    deletedItem.UnitPriceSnapshot = unitPrice;
                    deletedItem.ModifiedTime = now;
                }
                else
                {
                    basket.Items.Add(new BasketItem
                    {
                        ProductId = productId,
                        Quantity = quantity,
                        UnitPriceSnapshot = unitPrice,
                        CreatedTime = now,
                        ModifiedTime = now
                    });
                }
            }
            else
            {
                var nextQuantity = item.Quantity + quantity;
                if (hasTrackedInventory && nextQuantity > availableStock)
                    throw new InvalidOperationException($"موجودی کافی برای این محصول وجود ندارد (حداکثر موجودی قابل سفارش: {availableStock}).");

                item.Quantity = nextQuantity;
                item.UnitPriceSnapshot = unitPrice;
                item.ModifiedTime = now;
            }

            await _unitOfWork.SaveChangesAsync();

            var dto = await LoadHydratedBasketDtoAsync(ownerId);
            await SetCachedBasketSafeAsync(ownerId, dto);
            return dto;
        });
    }

    public async Task<BasketDto> UpdateItemQuantityAsync(string ownerId, long productId, int quantity)
    {
        ValidateOwnerId(ownerId);
        ownerId = ownerId.Trim();
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);

        return await WithBasketLockAsync(ownerId, async () =>
        {
            var basket = await _unitOfWork.Baskets.GetByOwnerIdForUpdateAsync(ownerId)
                ?? throw new KeyNotFoundException($"Basket for owner {ownerId} was not found.");

            var item = basket.Items.FirstOrDefault(existing => existing.ProductId == productId && !existing.IsDeleted)
                ?? throw new KeyNotFoundException($"Item with Product ID {productId} was not found.");

            var now = DateTime.UtcNow;
            if (quantity == 0)
            {
                basket.Items.Remove(item);
                _unitOfWork.Baskets.RemoveItem(item);
            }
            else
            {
                var product = await _unitOfWork.Products.GetByIdAsync(productId, query => query
                    .Include(p => p.Batches)
                    .Include(p => p.Stocks));

                if (product is null || product.IsDeleted)
                    throw new KeyNotFoundException($"Product with ID {productId} was not found.");

                var (hasTrackedInventory, availableStock) = ValidateProductAvailableForBasket(product);
                if (hasTrackedInventory && quantity > availableStock)
                    throw new InvalidOperationException($"موجودی کافی برای این محصول وجود ندارد (حداکثر موجودی قابل سفارش: {availableStock}).");

                item.Quantity = quantity;
                item.ModifiedTime = now;
            }

            basket.ModifiedTime = now;
            basket.ExpiresAt = now.Add(SqlBasketLifetime);
            await _unitOfWork.SaveChangesAsync();

            var dto = await LoadHydratedBasketDtoAsync(ownerId);
            await SetCachedBasketSafeAsync(ownerId, dto);
            return dto;
        });
    }

    public async Task<BasketDto> RemoveItemFromBasketAsync(string ownerId, long productId)
    {
        ValidateOwnerId(ownerId);
        ownerId = ownerId.Trim();

        return await WithBasketLockAsync(ownerId, async () =>
        {
            var basket = await _unitOfWork.Baskets.GetByOwnerIdForUpdateAsync(ownerId);
            if (basket is null)
            {
                await RemoveCachedBasketSafeAsync(ownerId);
                return CreateEmptyBasketDto(ownerId);
            }

            var matching = basket.Items.Where(item => item.ProductId == productId).ToList();
            if (matching.Count > 0)
            {
                foreach (var item in matching)
                {
                    basket.Items.Remove(item);
                    _unitOfWork.Baskets.RemoveItem(item);
                }

                var now = DateTime.UtcNow;
                basket.ModifiedTime = now;
                basket.ExpiresAt = now.Add(SqlBasketLifetime);
                await _unitOfWork.SaveChangesAsync();
            }

            var dto = await LoadHydratedBasketDtoAsync(ownerId);
            await SetCachedBasketSafeAsync(ownerId, dto);
            return dto;
        });
    }

    public async Task ClearBasketAsync(string ownerId)
    {
        ValidateOwnerId(ownerId);
        ownerId = ownerId.Trim();

        await WithBasketLockAsync(ownerId, async () =>
        {
            var basket = await _unitOfWork.Baskets.GetByOwnerIdForUpdateAsync(ownerId);
            if (basket is not null)
            {
                await _unitOfWork.Baskets.DeleteAsync(basket);
                await _unitOfWork.SaveChangesAsync();
            }

            await RemoveCachedBasketSafeAsync(ownerId);
        });
    }

    public async Task<BasketDto> MergeGuestBasketAsync(string guestId, string userId)
    {
        ValidateOwnerId(guestId);
        ValidateOwnerId(userId);
        guestId = guestId.Trim();
        userId = userId.Trim();

        if (string.Equals(guestId, userId, StringComparison.Ordinal))
        {
            return await GetBasketAsync(userId);
        }

        return await WithTwoBasketLocksAsync(guestId, userId, async () =>
        {
            await _unitOfWork.ExecuteInTransactionAsync(async _ =>
            {
                var now = DateTime.UtcNow;
                var guestBasket = await _unitOfWork.Baskets.GetByOwnerIdForUpdateAsync(guestId);
                if (guestBasket is null)
                {
                    return true;
                }

                var guestItems = guestBasket.Items.Where(item => !item.IsDeleted && item.Quantity > 0).ToList();
                if (guestItems.Count > 0)
                {
                    var userBasket = await _unitOfWork.Baskets.GetByOwnerIdForUpdateIncludingDeletedAsync(userId);
                    if (userBasket is null)
                    {
                        userBasket = new Basket
                        {
                            OwnerId = userId,
                            CreatedTime = now,
                            ModifiedTime = now,
                            ExpiresAt = now.Add(SqlBasketLifetime)
                        };
                        await _unitOfWork.Baskets.AddAsync(userBasket);
                    }
                    else
                    {
                        if (userBasket.IsDeleted)
                        {
                            userBasket.IsDeleted = false;
                            foreach (var staleItem in userBasket.Items)
                            {
                                staleItem.IsDeleted = true;
                                staleItem.ModifiedTime = now;
                            }
                        }

                        userBasket.ModifiedTime = now;
                        userBasket.ExpiresAt = now.Add(SqlBasketLifetime);
                    }

                    foreach (var guestItem in guestItems)
                    {
                        var existing = userBasket.Items
                            .FirstOrDefault(item => item.ProductId == guestItem.ProductId && !item.IsDeleted);

                        if (existing is null)
                        {
                            var deletedExisting = userBasket.Items
                                .FirstOrDefault(item => item.ProductId == guestItem.ProductId && item.IsDeleted);
                            if (deletedExisting is not null)
                            {
                                deletedExisting.IsDeleted = false;
                                deletedExisting.Quantity = guestItem.Quantity;
                                deletedExisting.UnitPriceSnapshot = guestItem.UnitPriceSnapshot;
                                deletedExisting.ModifiedTime = now;
                            }
                            else
                            {
                                userBasket.Items.Add(new BasketItem
                                {
                                    ProductId = guestItem.ProductId,
                                    Quantity = guestItem.Quantity,
                                    UnitPriceSnapshot = guestItem.UnitPriceSnapshot,
                                    CreatedTime = now,
                                    ModifiedTime = now
                                });
                            }
                        }
                        else
                        {
                            existing.Quantity += guestItem.Quantity;
                            if (guestItem.ModifiedTime >= existing.ModifiedTime)
                            {
                                existing.UnitPriceSnapshot = guestItem.UnitPriceSnapshot;
                            }
                            existing.ModifiedTime = now;
                        }
                    }
                }

                await _unitOfWork.Baskets.DeleteAsync(guestBasket);
                await _unitOfWork.SaveChangesAsync();
                return true;
            });

            await RemoveCachedBasketSafeAsync(guestId);

            var merged = await LoadHydratedBasketDtoAsync(userId);
            if (merged.Items.Count > 0)
            {
                await SetCachedBasketSafeAsync(userId, merged);
            }
            else
            {
                await RemoveCachedBasketSafeAsync(userId);
            }

            return merged;
        });
    }

    private async Task<BasketDto> LoadHydratedBasketDtoAsync(string ownerId)
    {
        var basket = await _unitOfWork.Baskets.GetByOwnerIdWithItemsAsync(ownerId);
        return basket is null ? CreateEmptyBasketDto(ownerId) : MapToDto(basket);
    }

    private static BasketDto MapToDto(Basket basket)
    {
        var dto = new BasketDto
        {
            Id = basket.Id.ToString(),
            UserId = basket.OwnerId,
            GuestId = basket.OwnerId,
            CreatedTime = basket.CreatedTime,
            ModifiedTime = basket.ModifiedTime,
            Items = basket.Items
                .Where(item => !item.IsDeleted)
                .OrderBy(item => item.Id)
                .Select(item =>
                {
                    var coverImage = item.Product?.Images?
                        .Where(image => !image.IsDeleted && !string.IsNullOrWhiteSpace(image.ImageUrl) &&
                                        !image.ImageUrl.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(image => image.IsPrimary)
                        .ThenBy(image => image.Id)
                        .Select(image => image.ImageUrl)
                        .FirstOrDefault();

                    return new BasketItemDto
                    {
                        Id = item.ProductId,
                        ProductId = item.ProductId,
                        ProductName = item.Product?.Name ?? string.Empty,
                        CoverImage = coverImage,
                        imageUrl = coverImage,
                        Quantity = item.Quantity,
                        UnitPrice = item.UnitPriceSnapshot
                    };
                })
                .ToList()
        };

        RefreshTotals(dto);
        return dto;
    }

    private async Task<BasketDto?> GetCachedBasketSafeAsync(string ownerId)
    {
        try
        {
            return await _cache.GetCachedDataAsync<BasketDto>(GetBasketKey(ownerId));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Redis basket read failed for owner '{OwnerId}'. Falling back to SQL Server.", ownerId);
            return null;
        }
    }

    private async Task SetCachedBasketSafeAsync(string ownerId, BasketDto basket)
    {
        try
        {
            await _cache.SetCachedDataAsync(GetBasketKey(ownerId), basket, CacheLifetime);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Redis basket write-through failed for owner '{OwnerId}'. SQL Server remains authoritative.", ownerId);
        }
    }

    private async Task RemoveCachedBasketSafeAsync(string ownerId)
    {
        try
        {
            await _cache.RemoveCachedDataAsync(GetBasketKey(ownerId));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Redis basket invalidation failed for owner '{OwnerId}'. SQL Server remains authoritative.", ownerId);
        }
    }

    private static BasketDto CreateEmptyBasketDto(string ownerId) => new()
    {
        Id = string.Empty,
        UserId = ownerId,
        GuestId = ownerId,
        CreatedTime = DateTime.UtcNow,
        ModifiedTime = DateTime.UtcNow
    };

    private static void RefreshTotals(BasketDto basket)
    {
        basket.TotalItems = basket.Items.Sum(item => item.Quantity);
        basket.TotalPrice = basket.Items.Sum(item => item.Quantity * item.UnitPrice);
    }

    private static bool PopulateClientImages(BasketDto basket)
    {
        var updated = false;
        foreach (var item in basket.Items)
        {
            if (!string.IsNullOrWhiteSpace(item.CoverImage) &&
                item.CoverImage.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                item.CoverImage = null;
                updated = true;
            }

            if (!string.IsNullOrWhiteSpace(item.imageUrl) &&
                item.imageUrl.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                item.imageUrl = null;
                updated = true;
            }

            if (string.IsNullOrWhiteSpace(item.imageUrl) && !string.IsNullOrWhiteSpace(item.CoverImage))
            {
                item.imageUrl = item.CoverImage;
                updated = true;
            }
        }

        return updated;
    }

    private static void ReactivateOrClearDeletedBasketItems(
        Basket basket,
        long productId,
        int quantity,
        decimal unitPrice,
        DateTime now)
    {
        BasketItem? reactivatedItem = null;
        foreach (var existing in basket.Items)
        {
            if (existing.ProductId == productId && reactivatedItem is null)
            {
                existing.IsDeleted = false;
                existing.Quantity = quantity;
                existing.UnitPriceSnapshot = unitPrice;
                existing.ModifiedTime = now;
                reactivatedItem = existing;
            }
            else if (!existing.IsDeleted)
            {
                existing.IsDeleted = true;
                existing.ModifiedTime = now;
            }
        }

        if (reactivatedItem is null)
        {
            basket.Items.Add(new BasketItem
            {
                ProductId = productId,
                Quantity = quantity,
                UnitPriceSnapshot = unitPrice,
                CreatedTime = now,
                ModifiedTime = now
            });
        }
    }

    private static (bool HasTrackedInventory, int AvailableStock) ValidateProductAvailableForBasket(Product product)
    {
        if (!product.IsActive || product.Status == ProductStatus.Inactive)
            throw new InvalidOperationException("این محصول در حال حاضر غیرفعال است و امکان افزودن به سبد خرید وجود ندارد.");

        if (product.Availability is ProductAvailability.Unavailable
            or ProductAvailability.Discontinued
            or ProductAvailability.OutOfStock
            or ProductAvailability.Draft)
        {
            throw new InvalidOperationException("این محصول در حال حاضر موجود نیست.");
        }

        var hasTrackedInventory =
            (product.Stocks?.Any(st => !st.IsDeleted) ?? false) ||
            (product.Batches?.Any(b => !b.IsDeleted && b.Quantity > 0) ?? false);

        var availableStock = ProductStockHelper.ResolveStockQuantity(product.Stocks, product.Batches);
        if (hasTrackedInventory && availableStock <= 0)
            throw new InvalidOperationException("موجودی این محصول به اتمام رسیده است.");

        return (hasTrackedInventory, availableStock);
    }

    private static void ValidateOwnerId(string ownerId)
    {
        if (string.IsNullOrWhiteSpace(ownerId))
            throw new ArgumentException("A user or guest identifier is required.", nameof(ownerId));
    }

    private static async Task<T> WithBasketLockAsync<T>(string ownerId, Func<Task<T>> action)
    {
        var basketLock = BasketLocks.GetOrAdd(ownerId, _ => new SemaphoreSlim(1, 1));
        await basketLock.WaitAsync();
        try
        {
            return await action();
        }
        finally
        {
            basketLock.Release();
        }
    }

    private static async Task WithBasketLockAsync(string ownerId, Func<Task> action)
    {
        await WithBasketLockAsync(ownerId, async () =>
        {
            await action();
            return true;
        });
    }

    private static async Task<T> WithTwoBasketLocksAsync<T>(string firstOwnerId, string secondOwnerId, Func<Task<T>> action)
    {
        var orderedFirst = string.CompareOrdinal(firstOwnerId, secondOwnerId) <= 0 ? firstOwnerId : secondOwnerId;
        var orderedSecond = string.CompareOrdinal(firstOwnerId, secondOwnerId) <= 0 ? secondOwnerId : firstOwnerId;

        var firstLock = BasketLocks.GetOrAdd(orderedFirst, _ => new SemaphoreSlim(1, 1));
        var secondLock = BasketLocks.GetOrAdd(orderedSecond, _ => new SemaphoreSlim(1, 1));

        await firstLock.WaitAsync();
        try
        {
            await secondLock.WaitAsync();
            try
            {
                return await action();
            }
            finally
            {
                secondLock.Release();
            }
        }
        finally
        {
            firstLock.Release();
        }
    }

    private static string GetBasketKey(string ownerId) => $"{BasketKeyPrefix}{ownerId}";
}
