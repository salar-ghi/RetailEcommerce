using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Application.Common;
using Domain.Enums;
using Domain.Models;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastructure.Repositories;


public class ProductRepository : Repository<Product, long>, IProductRepository
{
    public ProductRepository(AppDbContext context) : base(context) { }


    public async Task<IEnumerable<Product>> SearchProductsAsync(string searchTerm, int page = 1, int pageSize = 10)
    {
        return await _context.Products
            .Where(p => !p.IsDeleted && p.Name.Contains(searchTerm))
            .Include(p => p.Category)
            .Include(p => p.Brand)
            .Include(p => p.Batches)
            .Include(p => p.Stocks)
            .Include(p => p.Images)
            .OrderByDescending(p => p.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<Dictionary<int, int>> GetProductCountsGroupedByCategoryAsync()
    {
        return await _context.Products
            .AsNoTracking()
            .Where(p => p.IsActive && !p.IsDeleted)
            .GroupBy(p => p.CategoryId)
            .Select(g => new { CategoryId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CategoryId, x => x.Count);
    }

    public async Task<IReadOnlyList<long>> GetTopDiscountedProductIdsAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        if (take <= 0)
        {
            return Array.Empty<long>();
        }

        var query = _context.InventoryBatch
            .AsNoTracking()
            .Where(b => !b.IsDeleted &&
                        b.SellingPrice > 0 &&
                        b.CostPrice > b.SellingPrice &&
                        b.Product != null &&
                        !b.Product.IsDeleted &&
                        b.Product.IsActive);

        if (!_context.Database.IsRelational())
        {
            var rows = await query
                .Select(b => new
                {
                    b.ProductId,
                    Ratio = (b.CostPrice - b.SellingPrice) / b.CostPrice
                })
                .ToListAsync(cancellationToken);

            return rows
                .GroupBy(x => x.ProductId)
                .Select(g => new { ProductId = g.Key, MaxRatio = g.Max(x => x.Ratio) })
                .OrderByDescending(x => x.MaxRatio)
                .ThenByDescending(x => x.ProductId)
                .Take(take)
                .Select(x => x.ProductId)
                .ToList();
        }

        return await query
            .GroupBy(b => b.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                MaxDiscountRatio = g.Max(b => (b.CostPrice - b.SellingPrice) / b.CostPrice)
            })
            .OrderByDescending(x => x.MaxDiscountRatio)
            .ThenByDescending(x => x.ProductId)
            .Take(take)
            .Select(x => x.ProductId)
            .ToListAsync(cancellationToken);
    }

    public async Task<IEnumerable<Product>> GetProductsByCategoryAsync(int categoryId)
    {
        return await _context.Products
            .Where(p => !p.IsDeleted && p.CategoryId == categoryId && p.IsActive)
            .Include(p => p.Category)
            .Include(p => p.Brand)
            .Include(p => p.Batches)
            .Include(p => p.Stocks)
            .Include(p => p.Images)
            .OrderByDescending(p => p.Id)
            .AsNoTracking()
            .ToListAsync();
    }
    
    public async Task<List<Product>> GetMostSellingProductsInCategoryAsync(string categoryName, int count = 10)
    {
        return await _context.Products
            .Where(p => p.Category.Name == categoryName && p.IsActive)
            .Select(p => new
            {
                Product = p,
                TotalSold = p.OrderItems.Sum(oi => oi.Quantity)
            })
            .OrderByDescending(x => x.TotalSold)
            .Take(count)
            .Select(x => x.Product)
            .Include(p => p.Category)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<Product>> GetProductsByBrandAsync(int brandId)
    {
        return await _context.Products
            .Where(p => p.BrandId == brandId)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<Product>> GetProductsBySupplierAsync(int supplierId)
    {
        return await _context.Products
            .Where(p => p.Suppliers.Any(z => z.SupplierId == supplierId))
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<Product>> GetProductsByTagAsync(int tagId)
    {
        return await _context.Products
            .Where(p => p.Tags.Any(t => t.Id == tagId))
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<Product>> GetProductsByPriceRangeAsync(decimal minPrice, decimal maxPrice)
    {
        // SQL pre-filter: any strategy-resolved price (fifo, latest, lifo, average, highest, lowest)
        // lies between a product's minimum and maximum batch selling prices.
        return await _context.Products
            .Where(p => !p.IsDeleted && p.IsActive &&
                        p.Batches.Any(b => !b.IsDeleted && b.SellingPrice >= minPrice) &&
                        p.Batches.Any(b => !b.IsDeleted && b.SellingPrice <= maxPrice))
            .Include(p => p.Category)
            .Include(p => p.Brand)
            .Include(p => p.Batches)
            .Include(p => p.Stocks)
            .Include(p => p.Images)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<Product>> SearchByNameAsync(string name)
    {
        return await _context.Products
            .Where(p => !p.IsDeleted && p.Name.Contains(name))
            .Include(p => p.Category)
            .Include(p => p.Brand)
            .Include(p => p.Batches)
            .Include(p => p.Stocks)
            .Include(p => p.Images)
            .OrderByDescending(p => p.Id)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IEnumerable<ProductAttributeValue>> GetAttributeValuesByProductIdAsync(long productId)
    {
        return await _context.ProductAttributeValues
            .Where(value => value.ProductId == productId && !value.IsDeleted)
            .Include(value => value.AttributeDefinition).ThenInclude(definition => definition.Options)
            .Include(value => value.AttributeOption)
            .OrderBy(value => value.AttributeDefinition.SortOrder)
            .AsNoTracking()
            .ToListAsync();
    }

    public async Task<IReadOnlyList<ProductAttributeValue>> GetFilterableAttributeValuesForProductsAsync(IReadOnlyCollection<long> productIds)
    {
        if (productIds.Count == 0)
        {
            return Array.Empty<ProductAttributeValue>();
        }

        return await _context.ProductAttributeValues
            .AsNoTracking()
            .Where(value =>
                productIds.Contains(value.ProductId) &&
                !value.IsDeleted &&
                value.AttributeDefinition != null &&
                !value.AttributeDefinition.IsDeleted &&
                value.AttributeDefinition.IsFilterable)
            .Include(value => value.AttributeDefinition)
                .ThenInclude(definition => definition.Options.Where(option => !option.IsDeleted))
            .Include(value => value.AttributeOption)
            .OrderBy(value => value.AttributeDefinition.SortOrder)
            .ToListAsync();
    }

    public async Task<Product?> GetProductWithAttributeValuesAsync(long productId)
    {
        return await _context.Products
            .Include(product => product.AttributeValues)
            .FirstOrDefaultAsync(product => product.Id == productId && !product.IsDeleted);
    }

    public async Task<Product?> GetProductDetailsByIdAsync(long productId)
    {
        return await _context.Products
            .Where(product => product.Id == productId && !product.IsDeleted)
            .Include(product => product.Category)
            .Include(product => product.Brand)
            .Include(product => product.Suppliers).ThenInclude(productSupplier => productSupplier.Supplier)
            .Include(product => product.Batches)
            .Include(product => product.Stocks).ThenInclude(stock => stock.Space)
            .Include(product => product.Stocks).ThenInclude(stock => stock.Zone)
            .Include(product => product.Stocks).ThenInclude(stock => stock.Shelf)
            .Include(product => product.Stocks).ThenInclude(stock => stock.Warehouse)
            .Include(product => product.Attributes)
            .Include(product => product.AttributeValues).ThenInclude(value => value.AttributeDefinition).ThenInclude(definition => definition.Options)
            .Include(product => product.AttributeValues).ThenInclude(value => value.AttributeOption)
            .Include(product => product.Dimensions)
            .Include(product => product.Images)
            .Include(product => product.ContentBlocks)
            .Include(product => product.VariantDefinitions).ThenInclude(variant => variant.Options)
            .Include(product => product.Tags).ThenInclude(productTag => productTag.Tag)
            .AsSplitQuery()
            .AsNoTracking()
            .FirstOrDefaultAsync();
    }

    private const string StorefrontProductDetailBatchSql = """
        IF NOT EXISTS (SELECT 1 FROM dbo.Products WHERE Id = @productId AND IsDeleted = 0)
            RETURN;

        SELECT TOP (1)
            p.Id,
            p.Name,
            p.Description,
            p.Status,
            p.Availability,
            p.IsActive,
            p.HasExpirationDate,
            p.CategoryId,
            COALESCE(c.Name, N'') AS CategoryName,
            p.BrandId,
            COALESCE(b.Name, N'') AS BrandName,
            CASE
                WHEN b.ImageUrl IS NOT NULL AND LTRIM(b.ImageUrl) NOT LIKE N'data:%' THEN b.ImageUrl
                ELSE NULL
            END AS BrandLogo,
            p.PricingStrategy,
            p.SalesUnitMode,
            p.SalesUnitWeightUnit,
            p.SalesUnitPricePerWeightUnit,
            p.SalesUnitPackWeight,
            p.SalesUnitPackLabel,
            CASE
                WHEN EXISTS (SELECT 1 FROM dbo.ProductStocks st WHERE st.ProductId = p.Id AND st.IsDeleted = 0 AND st.Quantity > 0)
                    THEN COALESCE((SELECT SUM(st.Quantity - st.ReservedQuantity) FROM dbo.ProductStocks st WHERE st.ProductId = p.Id AND st.IsDeleted = 0 AND st.Quantity > 0), 0)
                ELSE COALESCE((SELECT SUM(ib.Quantity - ib.SoldQuantity) FROM dbo.InventoryBatch ib WHERE ib.ProductId = p.Id AND ib.IsDeleted = 0), 0)
            END AS StockQuantity,
            CAST(CASE
                WHEN EXISTS (SELECT 1 FROM dbo.InventoryBatch ib WHERE ib.ProductId = p.Id AND ib.IsDeleted = 0 AND ib.Quantity > 0) THEN 1
                ELSE 0
            END AS bit) AS HasStockTrackedBatches,
            COALESCE((SELECT AVG(CAST(r.Rating AS decimal(18, 4))) FROM dbo.ProductReviews r WHERE r.ProductId = p.Id AND r.IsDeleted = 0 AND r.IsApproved = 1 AND r.Status = N'Approved'), 0) AS Rating,
            COALESCE((SELECT COUNT(1) FROM dbo.ProductReviews r WHERE r.ProductId = p.Id AND r.IsDeleted = 0 AND r.IsApproved = 1 AND r.Status = N'Approved'), 0) AS ReviewCount,
            d.Id AS DimensionsId,
            d.Length AS DimLength,
            d.Width AS DimWidth,
            d.Height AS DimHeight,
            d.Weight AS DimWeight,
            d.DimensionUnit AS DimDimensionUnit,
            d.WeightUnit AS DimWeightUnit,
            p.WarrantyName,
            p.WarrantyDurationMonths
        FROM dbo.Products p
        LEFT JOIN dbo.Categories c ON c.Id = p.CategoryId
        LEFT JOIN dbo.Brands b ON b.Id = p.BrandId
        LEFT JOIN dbo.ProductDimensions d ON d.ProductId = p.Id AND d.IsDeleted = 0
        WHERE p.Id = @productId AND p.IsDeleted = 0;

        SELECT i.ImageUrl,
               i.Description,
               i.IsPrimary
        FROM dbo.ProductImages i
        WHERE i.ProductId = @productId
          AND i.IsDeleted = 0
          AND i.ImageUrl IS NOT NULL
          AND LTRIM(i.ImageUrl) NOT LIKE N'data:%'
        ORDER BY i.IsPrimary DESC, i.Id ASC;

        SELECT cb.Id,
               cb.ClientId,
               cb.Type,
               cb.Text,
               CASE
                   WHEN cb.ImageUrl IS NOT NULL AND LTRIM(cb.ImageUrl) NOT LIKE N'data:%' THEN cb.ImageUrl
                   ELSE NULL
               END AS ImageUrl,
               cb.Caption,
               cb.SortOrder
        FROM dbo.ProductContentBlocks cb
        WHERE cb.ProductId = @productId AND cb.IsDeleted = 0
        ORDER BY cb.SortOrder ASC, cb.Id ASC;

        SELECT pav.AttributeDefinitionId,
               ad.Code,
               ad.Name,
               ad.DataType,
               pav.StringValue,
               pav.IntValue,
               pav.DecimalValue,
               pav.BoolValue,
               pav.DateValue,
               pav.AttributeOptionId,
               pav.AttributeOptionIds,
               ao.Label AS SelectedOptionLabel,
               ao.Value AS SelectedOptionValue
        FROM dbo.ProductAttributeValues pav
        INNER JOIN dbo.AttributeDefinitions ad ON ad.Id = pav.AttributeDefinitionId AND ad.IsDeleted = 0
        LEFT JOIN dbo.AttributeOptions ao ON ao.Id = pav.AttributeOptionId
        WHERE pav.ProductId = @productId AND pav.IsDeleted = 0
        ORDER BY ad.SortOrder ASC;

        SELECT ao.Id,
               ao.AttributeDefinitionId,
               ao.Label,
               ao.Value,
               ao.SortOrder
        FROM dbo.AttributeOptions ao
        WHERE ao.IsDeleted = 0
          AND ao.AttributeDefinitionId IN (
              SELECT DISTINCT pav.AttributeDefinitionId
              FROM dbo.ProductAttributeValues pav
              INNER JOIN dbo.AttributeDefinitions ad ON ad.Id = pav.AttributeDefinitionId AND ad.IsDeleted = 0
              WHERE pav.ProductId = @productId AND pav.IsDeleted = 0
          )
        ORDER BY ao.AttributeDefinitionId ASC, ao.SortOrder ASC;

        SELECT vd.Id,
               vd.Name,
               vd.Type,
               vd.Required,
               vd.DisplayOrder
        FROM dbo.ProductVariantDefinition vd
        WHERE vd.ProductId = @productId AND vd.IsDeleted = 0
        ORDER BY vd.DisplayOrder ASC, vd.Id ASC;

        SELECT vo.DefinitionId,
               vo.DisplayValue,
               vo.ActualValue,
               vo.DisplayOrder,
               vo.PriceAdjustment,
               vo.StockQuantity,
               vo.Sku,
               vo.IsAvailable
        FROM dbo.ProductVariantOption vo
        INNER JOIN dbo.ProductVariantDefinition vd ON vd.Id = vo.DefinitionId
        WHERE vd.ProductId = @productId AND vd.IsDeleted = 0 AND vo.IsDeleted = 0
        ORDER BY vo.DefinitionId ASC, vo.DisplayOrder ASC, vo.Id ASC;

        SELECT COALESCE(t.Name, CAST(pt.TagId AS nvarchar(20))) AS TagName
        FROM dbo.ProductTags pt
        LEFT JOIN dbo.Tags t ON t.Id = pt.TagId
        WHERE pt.ProductId = @productId AND pt.IsDeleted = 0;

        SELECT ib.Id,
               ib.SellingPrice,
               ib.EffectiveDate,
               ib.CreatedTime,
               ib.Quantity,
               ib.SoldQuantity
        FROM dbo.InventoryBatch ib
        WHERE ib.ProductId = @productId AND ib.IsDeleted = 0;
        """;

    public async Task<StorefrontProductDetail?> GetStorefrontProductDetailByIdAsync(long productId)
    {
        if (_context.Database.IsSqlServer())
        {
            if (_context.Database.CurrentTransaction is not null)
            {
                return await ExecuteStorefrontProductDetailBatchAsync(productId);
            }

            var strategy = _context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(() => ExecuteStorefrontProductDetailBatchAsync(productId));
        }

        return await _context.Products
            .AsNoTracking()
            .Where(product => product.Id == productId && !product.IsDeleted)
            .Select(product => new StorefrontProductDetail
            {
                Id = product.Id,
                Name = product.Name,
                Description = product.Description,
                Status = product.Status,
                Availability = product.Availability,
                IsActive = product.IsActive,
                HasExpirationDate = product.HasExpirationDate,
                CategoryId = product.CategoryId,
                CategoryName = product.Category != null ? product.Category.Name : string.Empty,
                BrandId = product.BrandId,
                BrandName = product.Brand != null ? product.Brand.Name : string.Empty,
                BrandLogo = product.Brand != null && product.Brand.ImageUrl != null && !product.Brand.ImageUrl.StartsWith("data:")
                    ? product.Brand.ImageUrl
                    : null,
                PricingStrategy = product.PricingStrategy,
                WarrantyName = product.WarrantyName,
                WarrantyDurationMonths = product.WarrantyDurationMonths,
                SalesUnitMode = product.SalesUnitMode,
                SalesUnitWeightUnit = product.SalesUnitWeightUnit,
                SalesUnitPricePerWeightUnit = product.SalesUnitPricePerWeightUnit,
                SalesUnitPackWeight = product.SalesUnitPackWeight,
                SalesUnitPackLabel = product.SalesUnitPackLabel,
                StockQuantity = product.Stocks.Any(st => !st.IsDeleted && st.Quantity > 0)
                    ? (product.Stocks.Where(st => !st.IsDeleted && st.Quantity > 0).Sum(st => (int?)(st.Quantity - st.ReservedQuantity)) ?? 0)
                    : (product.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0),
                HasStockTrackedBatches = product.Batches.Any(b => !b.IsDeleted && b.Quantity > 0),
                Rating = product.Reviews
                    .Where(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved)
                    .Select(r => (decimal?)r.Rating)
                    .Average() ?? 0m,
                ReviewCount = product.Reviews.Count(r => !r.IsDeleted && r.IsApproved && r.Status == ProductReviewStatus.Approved),
                Images = product.Images
                    .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(i => i.IsPrimary)
                    .ThenBy(i => i.Id)
                    .Select(i => i.ImageUrl)
                    .ToList(),
                GalleryImages = product.Images
                    .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(i => i.IsPrimary)
                    .ThenBy(i => i.Id)
                    .Select(i => new StorefrontProductImage
                    {
                        ImageUrl = i.ImageUrl,
                        Description = i.Description,
                        IsPrimary = i.IsPrimary
                    })
                    .ToList(),
                ContentBlocks = product.ContentBlocks
                    .Where(block => !block.IsDeleted)
                    .OrderBy(block => block.SortOrder)
                    .ThenBy(block => block.Id)
                    .Select(block => new StorefrontProductContentBlock
                    {
                        Id = block.Id,
                        ClientId = block.ClientId,
                        Type = block.Type,
                        Text = block.Text,
                        ImageUrl = block.ImageUrl != null && !block.ImageUrl.StartsWith("data:")
                            ? block.ImageUrl
                            : null,
                        Caption = block.Caption,
                        SortOrder = block.SortOrder
                    })
                    .ToList(),
                AttributeValues = product.AttributeValues
                    .Where(value => !value.IsDeleted && value.AttributeDefinition != null && !value.AttributeDefinition.IsDeleted)
                    .OrderBy(value => value.AttributeDefinition.SortOrder)
                    .Select(value => new StorefrontProductAttributeValue
                    {
                        AttributeDefinitionId = value.AttributeDefinitionId,
                        Code = value.AttributeDefinition.Code,
                        Name = value.AttributeDefinition.Name,
                        DataType = value.AttributeDefinition.DataType,
                        StringValue = value.StringValue,
                        IntValue = value.IntValue,
                        DecimalValue = value.DecimalValue,
                        BoolValue = value.BoolValue,
                        DateValue = value.DateValue,
                        AttributeOptionId = value.AttributeOptionId,
                        AttributeOptionIds = value.AttributeOptionIds,
                        SelectedOptionLabel = value.AttributeOption != null ? value.AttributeOption.Label : null,
                        SelectedOptionValue = value.AttributeOption != null ? value.AttributeOption.Value : null,
                        DefinitionOptions = value.AttributeDefinition.Options
                            .Where(option => !option.IsDeleted)
                            .OrderBy(option => option.SortOrder)
                            .Select(option => new StorefrontAttributeOptionSnapshot
                            {
                                Id = option.Id,
                                Label = option.Label,
                                Value = option.Value,
                                SortOrder = option.SortOrder
                            })
                            .ToList()
                    })
                    .ToList(),
                VariantDefinitions = product.VariantDefinitions
                    .Where(variant => !variant.IsDeleted)
                    .OrderBy(variant => variant.DisplayOrder)
                    .ThenBy(variant => variant.Id)
                    .Select(variant => new StorefrontProductVariantDefinition
                    {
                        Name = variant.Name,
                        Type = variant.Type,
                        Required = variant.Required,
                        DisplayOrder = variant.DisplayOrder,
                        Options = variant.Options
                            .Where(option => !option.IsDeleted)
                            .OrderBy(option => option.DisplayOrder)
                            .ThenBy(option => option.Id)
                            .Select(option => new StorefrontProductVariantOption
                            {
                                DisplayValue = option.DisplayValue,
                                ActualValue = option.ActualValue,
                                DisplayOrder = option.DisplayOrder,
                                PriceAdjustment = option.PriceAdjustment,
                                StockQuantity = option.StockQuantity,
                                Sku = option.Sku,
                                IsAvailable = option.IsAvailable
                            })
                            .ToList()
                    })
                    .ToList(),
                Dimensions = product.Dimensions != null && !product.Dimensions.IsDeleted
                    ? new StorefrontProductDimensions
                    {
                        Length = product.Dimensions.Length,
                        Width = product.Dimensions.Width,
                        Height = product.Dimensions.Height,
                        Weight = product.Dimensions.Weight,
                        DimensionUnit = product.Dimensions.DimensionUnit,
                        WeightUnit = product.Dimensions.WeightUnit
                    }
                    : null,
                Tags = product.Tags
                    .Where(productTag => !productTag.IsDeleted)
                    .Select(productTag => productTag.Tag != null ? productTag.Tag.Name : productTag.TagId.ToString())
                    .ToList(),
                PriceBatches = product.Batches
                    .Where(batch => !batch.IsDeleted)
                    .Select(batch => new StorefrontProductPriceBatch
                    {
                        Id = batch.Id,
                        SellingPrice = batch.SellingPrice,
                        EffectiveDate = batch.EffectiveDate,
                        CreatedTime = batch.CreatedTime,
                        Quantity = batch.Quantity,
                        SoldQuantity = batch.SoldQuantity
                    })
                    .ToList()
            })
            .FirstOrDefaultAsync();
    }

    private async Task<StorefrontProductDetail?> ExecuteStorefrontProductDetailBatchAsync(long productId)
    {
        var connection = _context.Database.GetDbConnection();
        var shouldClose = connection.State != ConnectionState.Open;
        if (shouldClose)
        {
            await _context.Database.OpenConnectionAsync();
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = StorefrontProductDetailBatchSql;
            command.CommandType = CommandType.Text;
            command.Transaction = _context.Database.CurrentTransaction?.GetDbTransaction();

            var timeout = _context.Database.GetCommandTimeout();
            if (timeout.HasValue)
            {
                command.CommandTimeout = timeout.Value;
            }

            var parameter = command.CreateParameter();
            parameter.ParameterName = "@productId";
            parameter.DbType = DbType.Int64;
            parameter.Value = productId;
            command.Parameters.Add(parameter);

            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                return null;
            }

            var detail = new StorefrontProductDetail
            {
                Id = reader.GetInt64(0),
                Name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                Description = reader.IsDBNull(2) ? null : reader.GetString(2),
                Status = reader.IsDBNull(3) ? null : (ProductStatus)reader.GetInt32(3),
                Availability = (ProductAvailability)reader.GetInt32(4),
                IsActive = reader.GetBoolean(5),
                HasExpirationDate = reader.GetBoolean(6),
                CategoryId = reader.GetInt32(7),
                CategoryName = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                BrandId = reader.GetInt32(9),
                BrandName = reader.IsDBNull(10) ? string.Empty : reader.GetString(10),
                BrandLogo = reader.IsDBNull(11) ? null : reader.GetString(11),
                PricingStrategy = reader.IsDBNull(12) ? null : reader.GetString(12),
                SalesUnitMode = reader.IsDBNull(13) ? null : reader.GetString(13),
                SalesUnitWeightUnit = reader.IsDBNull(14) ? null : reader.GetString(14),
                SalesUnitPricePerWeightUnit = reader.IsDBNull(15) ? null : reader.GetDecimal(15),
                SalesUnitPackWeight = reader.IsDBNull(16) ? null : reader.GetDecimal(16),
                SalesUnitPackLabel = reader.IsDBNull(17) ? null : reader.GetString(17),
                StockQuantity = reader.IsDBNull(18) ? 0 : reader.GetInt32(18),
                HasStockTrackedBatches = !reader.IsDBNull(19) && reader.GetBoolean(19),
                Rating = reader.IsDBNull(20) ? 0m : reader.GetDecimal(20),
                ReviewCount = reader.IsDBNull(21) ? 0 : reader.GetInt32(21),
                Dimensions = reader.IsDBNull(22)
                    ? null
                    : new StorefrontProductDimensions
                    {
                        Length = reader.GetDecimal(23),
                        Width = reader.GetDecimal(24),
                        Height = reader.GetDecimal(25),
                        Weight = reader.GetDecimal(26),
                        DimensionUnit = reader.IsDBNull(27) ? null : reader.GetString(27),
                        WeightUnit = reader.IsDBNull(28) ? null : reader.GetString(28)
                    },
                WarrantyName = reader.IsDBNull(29) ? null : reader.GetString(29),
                WarrantyDurationMonths = reader.IsDBNull(30) ? null : reader.GetInt32(30)
            };

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (!reader.IsDBNull(0))
                    {
                        var imageUrl = reader.GetString(0);
                        detail.Images.Add(imageUrl);
                        detail.GalleryImages.Add(new StorefrontProductImage
                        {
                            ImageUrl = imageUrl,
                            Description = reader.IsDBNull(1) ? null : reader.GetString(1),
                            IsPrimary = !reader.IsDBNull(2) && reader.GetBoolean(2)
                        });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    detail.ContentBlocks.Add(new StorefrontProductContentBlock
                    {
                        Id = reader.GetInt64(0),
                        ClientId = reader.IsDBNull(1) ? null : reader.GetString(1),
                        Type = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        Text = reader.IsDBNull(3) ? null : reader.GetString(3),
                        ImageUrl = reader.IsDBNull(4) ? null : reader.GetString(4),
                        Caption = reader.IsDBNull(5) ? null : reader.GetString(5),
                        SortOrder = reader.GetInt32(6)
                    });
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    detail.AttributeValues.Add(new StorefrontProductAttributeValue
                    {
                        AttributeDefinitionId = reader.GetInt32(0),
                        Code = reader.IsDBNull(1) ? null : reader.GetString(1),
                        Name = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        DataType = (AttributeDataType)reader.GetInt32(3),
                        StringValue = reader.IsDBNull(4) ? null : reader.GetString(4),
                        IntValue = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                        DecimalValue = reader.IsDBNull(6) ? null : reader.GetDecimal(6),
                        BoolValue = reader.IsDBNull(7) ? null : reader.GetBoolean(7),
                        DateValue = reader.IsDBNull(8) ? null : reader.GetDateTime(8),
                        AttributeOptionId = reader.IsDBNull(9) ? null : reader.GetInt32(9),
                        AttributeOptionIds = reader.IsDBNull(10) ? null : reader.GetString(10),
                        SelectedOptionLabel = reader.IsDBNull(11) ? null : reader.GetString(11),
                        SelectedOptionValue = reader.IsDBNull(12) ? null : reader.GetString(12)
                    });
                }
            }

            if (await reader.NextResultAsync())
            {
                var optionsByDefId = new Dictionary<int, List<StorefrontAttributeOptionSnapshot>>();
                while (await reader.ReadAsync())
                {
                    var defId = reader.GetInt32(1);
                    if (!optionsByDefId.TryGetValue(defId, out var list))
                    {
                        list = new List<StorefrontAttributeOptionSnapshot>();
                        optionsByDefId[defId] = list;
                    }

                    list.Add(new StorefrontAttributeOptionSnapshot
                    {
                        Id = reader.GetInt32(0),
                        Label = reader.IsDBNull(2) ? null : reader.GetString(2),
                        Value = reader.IsDBNull(3) ? null : reader.GetString(3),
                        SortOrder = reader.GetInt32(4)
                    });
                }

                foreach (var attrValue in detail.AttributeValues)
                {
                    if (optionsByDefId.TryGetValue(attrValue.AttributeDefinitionId, out var list))
                    {
                        attrValue.DefinitionOptions = list;
                    }
                }
            }

            var variantMap = new Dictionary<int, StorefrontProductVariantDefinition>();
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var variantId = reader.GetInt32(0);
                    var variant = new StorefrontProductVariantDefinition
                    {
                        Name = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        Type = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                        Required = reader.GetBoolean(3),
                        DisplayOrder = reader.GetInt32(4)
                    };
                    detail.VariantDefinitions.Add(variant);
                    variantMap[variantId] = variant;
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var defId = reader.GetInt32(0);
                    if (variantMap.TryGetValue(defId, out var variant))
                    {
                        variant.Options.Add(new StorefrontProductVariantOption
                        {
                            DisplayValue = reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                            ActualValue = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                            DisplayOrder = reader.GetInt32(3),
                            PriceAdjustment = reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                            StockQuantity = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                            Sku = reader.IsDBNull(6) ? null : reader.GetString(6),
                            IsAvailable = reader.IsDBNull(7) ? null : reader.GetBoolean(7)
                        });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (!reader.IsDBNull(0))
                    {
                        detail.Tags.Add(reader.GetString(0));
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    detail.PriceBatches.Add(new StorefrontProductPriceBatch
                    {
                        Id = reader.GetInt64(0),
                        SellingPrice = reader.GetDecimal(1),
                        EffectiveDate = reader.GetDateTime(2),
                        CreatedTime = reader.GetDateTime(3),
                        Quantity = reader.GetInt32(4),
                        SoldQuantity = reader.GetInt32(5)
                    });
                }
            }

            return detail;
        }
        finally
        {
            stopwatch.Stop();
            RequestDbTimingContext.Record(stopwatch.Elapsed);
            if (shouldClose)
            {
                await _context.Database.CloseConnectionAsync();
            }
        }
    }

    public async Task<Product?> GetProductForUpdateByIdAsync(long productId)
    {
        return await _context.Products
            .AsTracking()
            .Where(product => product.Id == productId && !product.IsDeleted)
            .Include(p => p.Dimensions)
            .Include(p => p.Images)
            .Include(p => p.ContentBlocks)
            .Include(p => p.Tags)
            .Include(p => p.Suppliers)
            .Include(p => p.Batches)
            .Include(p => p.Stocks)
            .Include(p => p.Attributes)
            .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeDefinition).ThenInclude(d => d.Options)
            .Include(p => p.AttributeValues).ThenInclude(v => v.AttributeOption)
            .Include(p => p.VariantDefinitions).ThenInclude(v => v.Options)
            .AsSplitQuery()
            .FirstOrDefaultAsync();
    }

    public IQueryable<Product> GetActiveProductsSummaryQuery()
    {
        return _context.Products
            .AsNoTracking()
            .Where(product => !product.IsDeleted && product.IsActive)
            .Include(product => product.Category)
            .Include(product => product.Brand)
            .Include(product => product.Batches)
            .Include(product => product.Stocks)
            .Include(product => product.Images)
            .Include(product => product.ContentBlocks);
    }

}
