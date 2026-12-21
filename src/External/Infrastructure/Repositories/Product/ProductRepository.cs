using Domain.Models;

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
            .Include(p => p.ContentBlocks)
            .OrderByDescending(p => p.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .AsSplitQuery()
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

    public async Task<IEnumerable<Product>> GetProductsByCategoryAsync(int categoryId)
    {
        return await _context.Products
            .Where(p => !p.IsDeleted && p.CategoryId == categoryId && p.IsActive)
            .Include(p => p.Category)
            .Include(p => p.Brand)
            .Include(p => p.Batches)
            .Include(p => p.Stocks)
            .Include(p => p.Images)
            .Include(p => p.ContentBlocks)
            .OrderByDescending(p => p.Id)
            .AsSplitQuery()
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
            .Include(p => p.ContentBlocks)
            .AsSplitQuery()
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
            .Include(p => p.ContentBlocks)
            .OrderByDescending(p => p.Id)
            .AsSplitQuery()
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
            .AsSplitQuery()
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
            .AsSplitQuery()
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

    public async Task<StorefrontProductDetail?> GetStorefrontProductDetailByIdAsync(long productId)
    {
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
                    .Where(r => !r.IsDeleted)
                    .Select(r => (decimal?)r.Rating)
                    .Average() ?? 0m,
                ReviewCount = product.Reviews.Count(r => !r.IsDeleted),
                Images = product.Images
                    .Where(i => !i.IsDeleted && i.ImageUrl != null && !i.ImageUrl.StartsWith("data:"))
                    .OrderByDescending(i => i.IsPrimary)
                    .ThenBy(i => i.Id)
                    .Select(i => i.ImageUrl)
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
            .AsSplitQuery()
            .FirstOrDefaultAsync();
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
            .Include(product => product.ContentBlocks)
            .AsSplitQuery();
    }

}
