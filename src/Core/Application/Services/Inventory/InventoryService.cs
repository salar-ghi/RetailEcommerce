using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

public class InventoryService : IInventoryService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IFinanceService? _financeService;
    private readonly IHomeCacheService? _homeCacheService;
    private readonly IRedisCacheService? _cacheService;
    private readonly IMemoryCache? _memoryCache;

    public InventoryService(
        IUnitOfWork unitOfWork,
        IFinanceService? financeService = null,
        IHomeCacheService? homeCacheService = null,
        IRedisCacheService? cacheService = null,
        IMemoryCache? memoryCache = null)
    {
        _unitOfWork = unitOfWork;
        _financeService = financeService;
        _homeCacheService = homeCacheService;
        _cacheService = cacheService;
        _memoryCache = memoryCache;
    }

    public async Task<InventorySummaryDto> GetSummaryAsync()
    {
        var today = DateTime.UtcNow.Date;
        var expiringUntil = today.AddDays(30);

        var stockAgg = await _unitOfWork.ProductStocks
            .GetAll(s => !s.IsDeleted)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                TotalQuantity = g.Sum(s => s.Quantity),
                TotalReserved = g.Sum(s => s.ReservedQuantity)
            })
            .FirstOrDefaultAsync();

        var totalQuantity = stockAgg?.TotalQuantity ?? 0;
        var totalReserved = stockAgg?.TotalReserved ?? 0;
        var totalAvailable = Math.Max(0, totalQuantity - totalReserved);

        var activeProductsQuery = _unitOfWork.Products.GetAll(p => !p.IsDeleted && p.IsActive);
        var totalSkus = await activeProductsQuery.CountAsync();
        var (lowStockCount, outOfStockCount) = await ProductCardQueryHelper.ComputeStockHealthCountsAsync(activeProductsQuery);

        var expiringSoonCount = await _unitOfWork.ProductStocks
            .GetAll(s => !s.IsDeleted
                         && s.ProductInventoryBatchId != null
                         && s.ProductInventoryBatch != null
                         && !s.ProductInventoryBatch.IsDeleted
                         && s.Product != null
                         && !s.Product.IsDeleted
                         && s.Product.HasExpirationDate
                         && s.ProductInventoryBatch.ExpiryDate.HasValue
                         && s.ProductInventoryBatch.ExpiryDate.Value.Date >= today
                         && s.ProductInventoryBatch.ExpiryDate.Value.Date <= expiringUntil)
            .CountAsync();

        var spacesCount = await _unitOfWork.StorageSpaces.GetAll(space => !space.IsDeleted).CountAsync();
        var zoneCount = await _unitOfWork.StorageZones.GetAll(zone => !zone.IsDeleted && !zone.Space.IsDeleted).CountAsync();
        var shelfCount = await _unitOfWork.Shelves.GetAll(shelf => !shelf.IsDeleted && !shelf.Space.IsDeleted && (shelf.Zone == null || !shelf.Zone.IsDeleted)).CountAsync();

        return new InventorySummaryDto
        {
            TotalSkus = totalSkus,
            TotalStockUnits = totalQuantity,
            TotalQuantity = totalQuantity,
            TotalReserved = totalReserved,
            TotalAvailable = totalAvailable,
            LowStockCount = lowStockCount,
            OutOfStockCount = outOfStockCount,
            ExpiringSoonCount = expiringSoonCount,
            SpacesCount = spacesCount,
            SpaceCount = spacesCount,
            ZoneCount = zoneCount,
            ShelfCount = shelfCount
        };
    }

    public async Task<IEnumerable<StorageSpaceDto>> GetSpacesAsync()
    {
        var spaces = await _unitOfWork.StorageSpaces.GetAllAsync(q => q
            .Where(s => !s.IsDeleted)
            .Include(s => s.Zones.Where(z => !z.IsDeleted))
            .Include(s => s.Shelves.Where(sh => !sh.IsDeleted && (sh.Zone == null || !sh.Zone.IsDeleted))));
        return spaces.Select(MapSpace);
    }

    public async Task<StorageSpaceDto> GetSpaceByIdAsync(int id)
    {
        var space = await _unitOfWork.StorageSpaces
            .GetAll(space => space.Id == id && !space.IsDeleted)
            .Include(s => s.Zones.Where(z => !z.IsDeleted))
            .Include(s => s.Shelves.Where(sh => !sh.IsDeleted && (sh.Zone == null || !sh.Zone.IsDeleted)))
            .FirstOrDefaultAsync();
        return space == null ? throw new KeyNotFoundException($"Storage space with ID {id} not found.") : MapSpace(space);
    }

    public async Task<StorageSpaceDto> CreateSpaceAsync(CreateStorageSpaceDto dto)
    {
        var space = new StorageSpace
        {
            Name = dto.Name,
            Type = ParseSpaceType(dto.Type),
            Code = dto.Code,
            Address = dto.Address,
            Description = dto.Description,
            Capacity = dto.Capacity,
            Used = 0,
            IsActive = true
        };
        await _unitOfWork.StorageSpaces.AddAsync(space);
        await _unitOfWork.SaveChangesAsync();
        return MapSpace(space);
    }

    public async Task UpdateSpaceAsync(int id, CreateStorageSpaceDto dto)
    {
        var space = await _unitOfWork.StorageSpaces.GetByIdAsync(id);
        if (space == null || space.IsDeleted) throw new KeyNotFoundException($"Storage space with ID {id} not found.");
        space.Name = dto.Name;
        space.Type = ParseSpaceType(dto.Type);
        space.Code = dto.Code;
        space.Address = dto.Address;
        space.Description = dto.Description;
        space.Capacity = dto.Capacity;
        await _unitOfWork.StorageSpaces.UpdateAsync(space);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task DeleteSpaceAsync(int id)
    {
        var space = await _unitOfWork.StorageSpaces.GetByIdAsync(id);
        if (space == null) return;
        await _unitOfWork.StorageSpaces.DeleteAsync(space);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<StorageZoneDto>> GetZonesAsync(int? spaceId = null)
    {
        var zones = spaceId.HasValue
            ? await _unitOfWork.StorageZones.GetBySpaceIdAsync(spaceId.Value)
            : await _unitOfWork.StorageZones.GetAllAsync(q => q
                .Where(z => !z.IsDeleted && !z.Space.IsDeleted)
                .Include(z => z.Space)
                .Include(z => z.Shelves.Where(s => !s.IsDeleted)));
        return zones.Select(MapZone);
    }

    public async Task<StorageZoneDto> CreateZoneAsync(CreateStorageZoneDto dto)
    {
        await EnsureSpaceExists(dto.SpaceId);
        var zone = new StorageZone
        {
            SpaceId = dto.SpaceId,
            Name = dto.Name,
            Code = dto.Code,
            Description = dto.Description,
            IsActive = true
        };
        await _unitOfWork.StorageZones.AddAsync(zone);
        await _unitOfWork.SaveChangesAsync();
        return MapZone(zone);
    }

    public async Task UpdateZoneAsync(int id, CreateStorageZoneDto dto)
    {
        await EnsureSpaceExists(dto.SpaceId);
        var zone = await _unitOfWork.StorageZones.GetByIdAsync(id);
        if (zone == null || zone.IsDeleted) throw new KeyNotFoundException($"Storage zone with ID {id} not found.");
        zone.SpaceId = dto.SpaceId;
        zone.Name = dto.Name;
        zone.Code = dto.Code;
        zone.Description = dto.Description;
        await _unitOfWork.StorageZones.UpdateAsync(zone);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task DeleteZoneAsync(int id)
    {
        var zone = await _unitOfWork.StorageZones.GetByIdAsync(id);
        if (zone == null) return;
        await _unitOfWork.StorageZones.DeleteAsync(zone);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<ShelfDto>> GetShelvesAsync(int? spaceId = null, int? zoneId = null)
    {
        IEnumerable<Shelf> shelves;
        if (zoneId.HasValue)
            shelves = await _unitOfWork.Shelves.GetByZoneIdAsync(zoneId.Value);
        else if (spaceId.HasValue)
            shelves = await _unitOfWork.Shelves.GetBySpaceIdAsync(spaceId.Value);
        else
            shelves = await _unitOfWork.Shelves.GetAllAsync(q => q
                .Where(s => !s.IsDeleted && !s.Space.IsDeleted && (s.Zone == null || !s.Zone.IsDeleted))
                .Include(s => s.Space)
                .Include(s => s.Zone));

        return shelves.Select(MapShelf);
    }

    public async Task<ShelfDto> CreateShelfAsync(CreateShelfDto dto)
    {
        await ValidateShelfLocation(dto.SpaceId, dto.ZoneId);
        var shelf = new Shelf
        {
            SpaceId = dto.SpaceId,
            ZoneId = dto.ZoneId,
            Code = dto.Code,
            Name = dto.Name,
            Level = dto.Level,
            Row = dto.Row,
            Column = dto.Column,
            Capacity = dto.Capacity,
            Used = 0,
            IsActive = true
        };
        await _unitOfWork.Shelves.AddAsync(shelf);
        await _unitOfWork.SaveChangesAsync();
        return MapShelf(shelf);
    }

    public async Task UpdateShelfAsync(int id, CreateShelfDto dto)
    {
        await ValidateShelfLocation(dto.SpaceId, dto.ZoneId);
        var shelf = await _unitOfWork.Shelves.GetByIdAsync(id);
        if (shelf == null || shelf.IsDeleted) throw new KeyNotFoundException($"Shelf with ID {id} not found.");
        shelf.SpaceId = dto.SpaceId;
        shelf.ZoneId = dto.ZoneId;
        shelf.Code = dto.Code;
        shelf.Name = dto.Name;
        shelf.Level = dto.Level;
        shelf.Row = dto.Row;
        shelf.Column = dto.Column;
        shelf.Capacity = dto.Capacity;
        await _unitOfWork.Shelves.UpdateAsync(shelf);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task DeleteShelfAsync(int id)
    {
        var shelf = await _unitOfWork.Shelves.GetByIdAsync(id);
        if (shelf == null) return;
        await _unitOfWork.Shelves.DeleteAsync(shelf);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task<IEnumerable<InventoryStockDto>> GetStockAsync(long? productId = null, int? spaceId = null, int? zoneId = null, int? shelfId = null)
    {
        IEnumerable<ProductStock> stocks = productId.HasValue
            ? await _unitOfWork.ProductStocks.GetByProductLocationsAsync(productId.Value)
            : await _unitOfWork.ProductStocks.GetByStorageScopeAsync(spaceId, zoneId, shelfId);

        if (productId.HasValue && (spaceId.HasValue || zoneId.HasValue || shelfId.HasValue))
        {
            stocks = stocks
                .Where(s => !spaceId.HasValue || s.SpaceId == spaceId.Value)
                .Where(s => !zoneId.HasValue || s.ZoneId == zoneId.Value)
                .Where(s => !shelfId.HasValue || s.ShelfId == shelfId.Value);
        }

        return stocks.Select(MapStock);
    }

    public async Task<StockInputDto> RegisterInputAsync(InventoryInputDto dto)
    {
        if (dto.Quantity <= 0) throw new ArgumentException("Quantity must be positive.");
        await ValidateStockLocation(dto.SpaceId, dto.ZoneId, dto.ShelfId);
        var product = await _unitOfWork.Products.GetByIdAsync(dto.ProductId);
        if (product == null) throw new KeyNotFoundException($"Product with ID {dto.ProductId} not found.");

        Shelf shelf = null;
        if (dto.ShelfId.HasValue)
            shelf = await _unitOfWork.Shelves.GetByIdAsync(dto.ShelfId.Value);

        var resolvedSpaceId = dto.SpaceId ?? shelf?.SpaceId;
        var resolvedZoneId = dto.ZoneId ?? shelf?.ZoneId;
        var receivedDate = dto.ReceivedDate ?? DateTime.UtcNow;
        var salePrice = dto.SalePrice ?? dto.SellingPrice ?? 0m;
        var pricingTier = string.IsNullOrWhiteSpace(dto.PricingTier) ? "retail" : dto.PricingTier.Trim();

        if (pricingTier.Length > 50)
            throw new ArgumentException("Pricing tier cannot exceed 50 characters.");

        if (dto.SupplierId.HasValue)
        {
            var supplier = await _unitOfWork.Suppliers.GetByIdAsync(dto.SupplierId.Value);
            if (supplier == null || supplier.IsDeleted)
                throw new KeyNotFoundException($"Supplier with ID {dto.SupplierId.Value} not found.");
        }

        var explicitPaymentMode = dto.PaymentMode;
        InventoryPaymentMode? resolvedPaymentMode = explicitPaymentMode
            ?? (!string.IsNullOrWhiteSpace(dto.FinanceAccountId)
                ? InventoryPaymentMode.PaidNow
                : dto.SupplierId.HasValue
                    ? InventoryPaymentMode.SupplierCredit
                    : null);

        var shouldPostToFinance = _financeService is not null
                                  && resolvedPaymentMode.HasValue
                                  && (dto.CostPrice ?? 0m) > 0m;

        if (shouldPostToFinance)
        {
            var requestedCurrency = FinanceMoney.ParseCurrency(dto.Currency, FinanceCurrency.IRR);
            if (!explicitPaymentMode.HasValue && requestedCurrency is not (FinanceCurrency.IRR or FinanceCurrency.IRT))
            {
                shouldPostToFinance = false;
            }
        }

        if (shouldPostToFinance)
        {
            await _financeService!.EnsureDefaultsAsync();
        }

        var (stock, batch, existingBatches) = await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var existingBatchesInner = await _unitOfWork.Products.GetAll(p => p.Id == dto.ProductId)
                .SelectMany(p => p.Batches.Where(b => !b.IsDeleted))
                .OrderByDescending(b => b.EffectiveDate)
                .ThenByDescending(b => b.CreatedTime)
                .ThenByDescending(b => b.Id)
                .ToListAsync(ct);
            var fallbackCurrency = existingBatchesInner.FirstOrDefault()?.Currency;

            var batchInner = new ProductInventoryBatch
            {
                ProductId = dto.ProductId,
                BatchNumber = string.IsNullOrWhiteSpace(dto.BatchNumber) ? $"B-{dto.ProductId}-{receivedDate:yyyyMMddHHmmss}" : dto.BatchNumber.Trim(),
                CostPrice = dto.CostPrice ?? 0m,
                SellingPrice = salePrice,
                Currency = string.IsNullOrWhiteSpace(dto.Currency)
                    ? (string.IsNullOrWhiteSpace(fallbackCurrency) ? "IRR" : fallbackCurrency)
                    : dto.Currency.Trim(),
                PricingTier = pricingTier,
                EffectiveDate = receivedDate,
                ExpiryDate = product.HasExpirationDate ? dto.ExpiryDate : null,
                Quantity = dto.Quantity,
                SoldQuantity = 0,
                Notes = dto.Notes?.Trim() ?? string.Empty,
                SupplierId = dto.SupplierId
            };

            var stockInner = new ProductStock
            {
                ProductId = dto.ProductId,
                ProductInventoryBatch = batchInner,
                ProductVariantOptionId = dto.ProductVariantOptionId,
                Sku = dto.Sku,
                Quantity = dto.Quantity,
                ReservedQuantity = 0,
                ReorderThreshold = dto.ReorderThreshold,
                MinimumStockLevel = dto.MinimumStockLevel,
                SpaceId = resolvedSpaceId,
                ZoneId = resolvedZoneId,
                ShelfId = dto.ShelfId,
                LocationNote = dto.LocationNote ?? dto.Notes ?? string.Empty
            };

            await _unitOfWork.ProductStocks.AddAsync(stockInner);
            product.SpaceId = resolvedSpaceId;
            product.ZoneId = resolvedZoneId;
            product.ShelfId = dto.ShelfId;
            product.StorageLocationNote = dto.LocationNote ?? product.StorageLocationNote ?? string.Empty;
            await _unitOfWork.Products.UpdateAsync(product);

            StorageSpace space = null;
            if (resolvedSpaceId.HasValue)
            {
                space = await _unitOfWork.StorageSpaces.GetByIdAsync(resolvedSpaceId.Value);
                if (space != null && space.Capacity > 0 && space.Used + dto.Quantity > space.Capacity)
                {
                    throw new InvalidOperationException($"Storage space '{space.Name}' capacity limit reached. Available capacity: {space.Capacity - space.Used}, requested: {dto.Quantity}.");
                }
            }

            if (shelf != null && shelf.Capacity > 0 && shelf.Used + dto.Quantity > shelf.Capacity)
            {
                throw new InvalidOperationException($"Shelf '{shelf.Name ?? shelf.Code}' capacity limit reached. Available capacity: {shelf.Capacity - shelf.Used}, requested: {dto.Quantity}.");
            }

            if (space != null)
            {
                space.Used += dto.Quantity;
                await _unitOfWork.StorageSpaces.UpdateAsync(space);
            }

            if (shelf != null)
            {
                shelf.Used += dto.Quantity;
                await _unitOfWork.Shelves.UpdateAsync(shelf);
            }

            await _unitOfWork.SaveChangesAsync();

            if (shouldPostToFinance && batchInner.CostPrice > 0m)
            {
                var batchCurrency = FinanceMoney.ParseCurrency(batchInner.Currency, FinanceCurrency.IRR);
                if (explicitPaymentMode.HasValue || batchCurrency is FinanceCurrency.IRR or FinanceCurrency.IRT)
                {
                    var totalCost = FinanceMoney.ToCanonical(batchInner.CostPrice, batchCurrency) * batchInner.Quantity;
                    if (totalCost > 0m)
                    {
                        await _financeService!.RecordInventoryPurchaseAsync(new RecordInventoryPurchaseDto
                        {
                            InventoryBatchId = batchInner.Id,
                            BatchNumber = batchInner.BatchNumber,
                            SupplierId = batchInner.SupplierId,
                            BranchId = dto.BranchId,
                            FinanceAccountId = dto.FinanceAccountId,
                            PaymentMode = resolvedPaymentMode!.Value,
                            TotalCost = totalCost,
                            Currency = FinanceMoney.CanonicalCurrency,
                            InvoiceNumber = dto.InvoiceNumber,
                            DueDate = dto.DueDate,
                            PurchaseDate = receivedDate,
                            Notes = dto.Notes
                        }, ct);
                    }
                }
            }

            return (stockInner, batchInner, existingBatchesInner);
        });

        stock.Product = product;
        await ProductStockHelper.InvalidateProductCachesAsync(product.Id, _homeCacheService, _cacheService, _memoryCache);

        var allBatches = existingBatches.Append(batch).ToList();
        var mapped = MapInput(stock);
        mapped.PricingStrategy = ProductPricingCalculator.NormalizeStrategy(product.PricingStrategy);
        mapped.CurrentProductPrice = ProductPricingCalculator.ResolveDisplayPrice(product.PricingStrategy, allBatches);
        return mapped;
    }

    public async Task<IEnumerable<StockInputDto>> GetInputsAsync(long? productId = null, int? supplierId = null, DateTime? from = null, DateTime? to = null)
    {
        var query = BuildInputsQuery();
        if (productId.HasValue) query = query.Where(s => s.ProductId == productId.Value);
        if (supplierId.HasValue) query = query.Where(s => s.ProductInventoryBatch.SupplierId == supplierId.Value);
        if (from.HasValue) query = query.Where(s => s.ProductInventoryBatch.EffectiveDate >= from.Value);
        if (to.HasValue) query = query.Where(s => s.ProductInventoryBatch.EffectiveDate <= to.Value);
        return await query.OrderByDescending(s => s.ProductInventoryBatch.EffectiveDate).ThenByDescending(s => s.Id).Select(s => MapInput(s)).ToListAsync();
    }

    public async Task<PagedResultDto<StockInputDto>> GetInputsPagedAsync(
        InventoryInputsQueryParams queryParams,
        CancellationToken cancellationToken = default)
    {
        queryParams ??= new InventoryInputsQueryParams();
        var page = queryParams.ResolvedPage;
        var pageSize = queryParams.ResolvedPageSize;

        var query = _unitOfWork.ProductStocks
            .GetAll(s => !s.IsDeleted && s.ProductInventoryBatchId != null && s.ProductInventoryBatch != null && !s.ProductInventoryBatch.IsDeleted)
            .AsNoTracking();

        if (queryParams.ProductId.HasValue)
        {
            var productId = queryParams.ProductId.Value;
            query = query.Where(s => s.ProductId == productId);
        }

        if (queryParams.SupplierId.HasValue)
        {
            var supplierId = queryParams.SupplierId.Value;
            query = query.Where(s => s.ProductInventoryBatch!.SupplierId == supplierId);
        }

        if (queryParams.From.HasValue)
        {
            var from = queryParams.From.Value;
            query = query.Where(s => s.ProductInventoryBatch!.EffectiveDate >= from);
        }

        if (queryParams.To.HasValue)
        {
            var to = queryParams.To.Value;
            if (to.TimeOfDay == TimeSpan.Zero)
            {
                var toExclusive = to.Date.AddDays(1);
                query = query.Where(s => s.ProductInventoryBatch!.EffectiveDate < toExclusive);
            }
            else
            {
                query = query.Where(s => s.ProductInventoryBatch!.EffectiveDate <= to);
            }
        }

        if (!string.IsNullOrWhiteSpace(queryParams.Search))
        {
            var search = queryParams.Search.Trim().ToLower();
            query = query.Where(s =>
                (s.Product != null && s.Product.Name != null && s.Product.Name.ToLower().Contains(search)) ||
                (s.ProductInventoryBatch!.BatchNumber != null && s.ProductInventoryBatch.BatchNumber.ToLower().Contains(search)) ||
                (s.ProductInventoryBatch.Supplier != null && s.ProductInventoryBatch.Supplier.Name != null && s.ProductInventoryBatch.Supplier.Name.ToLower().Contains(search)) ||
                (s.ProductInventoryBatch.Notes != null && s.ProductInventoryBatch.Notes.ToLower().Contains(search)));
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(s => s.ProductInventoryBatch!.EffectiveDate)
            .ThenByDescending(s => s.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new StockInputDto
            {
                Id = s.ProductInventoryBatchId ?? s.Id,
                ProductId = s.ProductId,
                ProductName = s.Product != null ? s.Product.Name : null,
                BatchNumber = s.ProductInventoryBatch!.BatchNumber,
                Quantity = s.ProductInventoryBatch.Quantity,
                SoldQuantity = s.ProductInventoryBatch.SoldQuantity,
                CostPrice = s.ProductInventoryBatch.CostPrice,
                SalePrice = s.ProductInventoryBatch.SellingPrice,
                Currency = s.ProductInventoryBatch.Currency,
                PricingTier = s.ProductInventoryBatch.PricingTier,
                SupplierId = s.ProductInventoryBatch.SupplierId,
                SupplierName = s.ProductInventoryBatch.Supplier != null ? s.ProductInventoryBatch.Supplier.Name : null,
                SpaceId = s.SpaceId,
                SpaceName = s.Space != null ? s.Space.Name : null,
                ZoneId = s.ZoneId,
                ZoneName = s.Zone != null ? s.Zone.Name : null,
                ShelfId = s.ShelfId,
                ShelfCode = s.Shelf != null ? s.Shelf.Code : null,
                ReceivedDate = s.ProductInventoryBatch.EffectiveDate,
                ExpiryDate = s.ProductInventoryBatch.ExpiryDate,
                Notes = s.ProductInventoryBatch.Notes ?? s.LocationNote,
                CreatedAt = s.ProductInventoryBatch.CreatedTime
            })
            .ToListAsync(cancellationToken);

        return new PagedResultDto<StockInputDto>
        {
            Items = items,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<IEnumerable<StockInputDto>> GetRecentInputsAsync(int limit = 10)
    {
        limit = Math.Clamp(limit, 1, 200);
        return await BuildInputsQuery().OrderByDescending(s => s.ProductInventoryBatch.EffectiveDate).ThenByDescending(s => s.Id).Take(limit).Select(s => MapInput(s)).ToListAsync();
    }

    public async Task<IEnumerable<StockInputDto>> GetExpiringInputsAsync(int days = 30)
    {
        days = Math.Clamp(days, 1, 3650);
        var today = DateTime.UtcNow.Date;
        var until = today.AddDays(days);
        return await BuildInputsQuery()
            .Where(s => s.Product != null
                        && s.Product.HasExpirationDate
                        && s.ProductInventoryBatch.ExpiryDate.HasValue
                        && s.ProductInventoryBatch.ExpiryDate.Value.Date >= today
                        && s.ProductInventoryBatch.ExpiryDate.Value.Date <= until)
            .OrderBy(s => s.ProductInventoryBatch.ExpiryDate)
            .ThenBy(s => s.ProductInventoryBatch.EffectiveDate)
            .Select(s => MapInput(s))
            .ToListAsync();
    }

    public async Task ReserveAsync(long stockId, int quantity)
    {
        var stock = await _unitOfWork.ProductStocks.GetByIdAsync(stockId);
        if (stock == null) throw new KeyNotFoundException($"Stock with ID {stockId} not found.");
        if (quantity <= 0) throw new ArgumentException("Quantity must be positive.");
        if (stock.AvailableQuantity < quantity) throw new InvalidOperationException("Not enough available stock to reserve.");
        stock.ReservedQuantity += quantity;
        await _unitOfWork.ProductStocks.UpdateAsync(stock);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(stock.ProductId, _homeCacheService, _cacheService, _memoryCache);
    }

    public async Task ReleaseReservationAsync(long stockId, int quantity)
    {
        var stock = await _unitOfWork.ProductStocks.GetByIdAsync(stockId);
        if (stock == null) throw new KeyNotFoundException($"Stock with ID {stockId} not found.");
        if (quantity <= 0) throw new ArgumentException("Quantity must be positive.");
        stock.ReservedQuantity = Math.Max(0, stock.ReservedQuantity - quantity);
        await _unitOfWork.ProductStocks.UpdateAsync(stock);
        await _unitOfWork.SaveChangesAsync();
        await ProductStockHelper.InvalidateProductCachesAsync(stock.ProductId, _homeCacheService, _cacheService, _memoryCache);
    }

    private async Task EnsureSpaceExists(int spaceId)
    {
        var space = await _unitOfWork.StorageSpaces.GetByIdAsync(spaceId);
        if (space == null || space.IsDeleted) throw new KeyNotFoundException($"Storage space with ID {spaceId} not found.");
    }

    private async Task ValidateShelfLocation(int spaceId, int? zoneId)
    {
        await EnsureSpaceExists(spaceId);
        if (!zoneId.HasValue) return;
        var zone = await _unitOfWork.StorageZones.GetByIdAsync(zoneId.Value);
        if (zone == null || zone.IsDeleted) throw new KeyNotFoundException($"Storage zone with ID {zoneId.Value} not found.");
        if (zone.SpaceId != spaceId) throw new InvalidOperationException("Selected zone does not belong to selected storage space.");
    }

    private async Task ValidateStockLocation(int? spaceId, int? zoneId, int? shelfId)
    {
        if (shelfId.HasValue)
        {
            var shelf = await _unitOfWork.Shelves.GetByIdAsync(shelfId.Value);
            if (shelf == null || shelf.IsDeleted) throw new KeyNotFoundException($"Shelf with ID {shelfId.Value} not found.");
            if (spaceId.HasValue && shelf.SpaceId != spaceId.Value) throw new InvalidOperationException("Selected shelf does not belong to selected storage space.");
            if (zoneId.HasValue && shelf.ZoneId != zoneId.Value) throw new InvalidOperationException("Selected shelf does not belong to selected zone.");
        }
        else if (zoneId.HasValue)
        {
            var zone = await _unitOfWork.StorageZones.GetByIdAsync(zoneId.Value);
            if (zone == null || zone.IsDeleted) throw new KeyNotFoundException($"Storage zone with ID {zoneId.Value} not found.");
            if (spaceId.HasValue && zone.SpaceId != spaceId.Value) throw new InvalidOperationException("Selected zone does not belong to selected storage space.");
        }
        else if (spaceId.HasValue)
        {
            await EnsureSpaceExists(spaceId.Value);
        }
    }

    private static StorageSpaceType ParseSpaceType(string type)
    {
        if (Enum.TryParse<StorageSpaceType>(type, true, out var parsed)) return parsed;
        return type switch
        {
            "store_floor" => StorageSpaceType.StoreFloor,
            "back_room" => StorageSpaceType.BackRoom,
            "dark_store" => StorageSpaceType.DarkStore,
            _ => StorageSpaceType.Other
        };
    }

    private static string FormatSpaceType(StorageSpaceType type) => type switch
    {
        StorageSpaceType.StoreFloor => "store_floor",
        StorageSpaceType.BackRoom => "back_room",
        StorageSpaceType.DarkStore => "dark_store",
        _ => type.ToString().ToLowerInvariant()
    };

    private static StorageSpaceDto MapSpace(StorageSpace space) => new()
    {
        Id = space.Id,
        Name = space.Name,
        Type = FormatSpaceType(space.Type),
        Code = space.Code,
        Address = space.Address,
        Description = space.Description,
        Capacity = space.Capacity,
        Used = space.Used,
        IsActive = space.IsActive,
        ZoneCount = space.Zones?.Count(z => !z.IsDeleted) ?? 0,
        ShelfCount = space.Shelves?.Count(shelf => !shelf.IsDeleted && (shelf.Zone == null || !shelf.Zone.IsDeleted)) ?? 0
    };

    private static StorageZoneDto MapZone(StorageZone zone) => new()
    {
        Id = zone.Id,
        SpaceId = zone.SpaceId,
        SpaceName = zone.Space?.Name,
        Name = zone.Name,
        Code = zone.Code,
        Description = zone.Description,
        IsActive = zone.IsActive,
        ShelfCount = zone.Shelves?.Count(shelf => !shelf.IsDeleted) ?? 0
    };

    private static ShelfDto MapShelf(Shelf shelf) => new()
    {
        Id = shelf.Id,
        SpaceId = shelf.SpaceId,
        SpaceName = shelf.Space?.Name,
        ZoneId = shelf.ZoneId,
        ZoneName = shelf.Zone?.Name,
        Code = shelf.Code,
        Name = shelf.Name,
        Level = shelf.Level,
        Row = shelf.Row,
        Column = shelf.Column,
        Capacity = shelf.Capacity,
        Used = shelf.Used,
        IsActive = shelf.IsActive
    };

    private IQueryable<ProductStock> BuildInputsQuery() => _unitOfWork.ProductStocks.GetAll()
        .Where(s => s.ProductInventoryBatchId != null && s.ProductInventoryBatch != null)
        .Include(s => s.Product)
        .Include(s => s.ProductInventoryBatch)
            .ThenInclude(b => b.Supplier)
        .Include(s => s.Space)
        .Include(s => s.Zone)
        .Include(s => s.Shelf);

    private static StockInputDto MapInput(ProductStock stock) => new()
    {
        Id = stock.ProductInventoryBatchId ?? stock.Id,
        ProductId = stock.ProductId,
        ProductName = stock.Product?.Name,
        BatchNumber = stock.ProductInventoryBatch?.BatchNumber,
        Quantity = stock.ProductInventoryBatch?.Quantity ?? stock.Quantity,
        SoldQuantity = stock.ProductInventoryBatch?.SoldQuantity ?? 0,
        CostPrice = stock.ProductInventoryBatch?.CostPrice ?? 0m,
        SalePrice = stock.ProductInventoryBatch?.SellingPrice ?? 0m,
        Currency = stock.ProductInventoryBatch?.Currency,
        PricingTier = stock.ProductInventoryBatch?.PricingTier,
        SupplierId = stock.ProductInventoryBatch?.SupplierId,
        SupplierName = stock.ProductInventoryBatch?.Supplier?.Name,
        SpaceId = stock.SpaceId,
        SpaceName = stock.Space?.Name,
        ZoneId = stock.ZoneId,
        ZoneName = stock.Zone?.Name,
        ShelfId = stock.ShelfId,
        ShelfCode = stock.Shelf?.Code,
        ReceivedDate = stock.ProductInventoryBatch?.EffectiveDate ?? stock.CreatedTime,
        ExpiryDate = stock.ProductInventoryBatch?.ExpiryDate,
        Notes = stock.ProductInventoryBatch?.Notes ?? stock.LocationNote,
        CreatedAt = stock.ProductInventoryBatch?.CreatedTime ?? stock.CreatedTime
    };

    private static InventoryStockDto MapStock(ProductStock stock) => new()
    {
        Id = stock.Id,
        ProductId = stock.ProductId,
        ProductName = stock.Product?.Name,
        ProductInventoryBatchId = stock.ProductInventoryBatchId,
        ProductVariantOptionId = stock.ProductVariantOptionId,
        Sku = stock.Sku,
        Quantity = stock.Quantity,
        ReservedQuantity = stock.ReservedQuantity,
        AvailableQuantity = stock.AvailableQuantity,
        ReorderThreshold = stock.ReorderThreshold,
        MinimumStockLevel = stock.MinimumStockLevel,
        SpaceId = stock.SpaceId,
        SpaceName = stock.Space?.Name,
        ZoneId = stock.ZoneId,
        ZoneName = stock.Zone?.Name,
        ShelfId = stock.ShelfId,
        ShelfCode = stock.Shelf?.Code,
        ShelfName = stock.Shelf?.Name,
        LocationNote = stock.LocationNote
    };
}
