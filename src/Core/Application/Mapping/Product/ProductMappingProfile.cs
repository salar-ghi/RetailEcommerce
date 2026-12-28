namespace Application.Mapping;

public class ProductMappingProfile : IRegister
{
    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<Product, ProductDto>()
            .Map(d => d.Id, s => (int)s.Id)
            .Map(d => d.Status, s => s.Status.HasValue ? s.Status.Value.ToString().ToLower() : null)
            .Map(d => d.Availability, s => s.Availability.ToString().ToLower())
            .Map(d => d.LegacyStatus, s => s.Availability == ProductAvailability.Discontinued ? "discontinued" : s.IsActive ? "active" : null)
            .Map(d => d.Price, s => ProductPricingCalculator.ResolveDisplayPrice(s))
            .Map(d => d.PricingStrategy, s => ProductPricingCalculator.NormalizeStrategy(s.PricingStrategy))
            .Map(d => d.WarrantyName, s => s.WarrantyName)
            .Map(d => d.WarrantyDurationMonths, s => s.WarrantyDurationMonths)
            .Map(d => d.WarrantyLabel, s => ProductWarrantyHelper.BuildWarrantyLabel(s.WarrantyName, s.WarrantyDurationMonths))
            .Map(d => d.StockQuantity, s => ProductStockHelper.ResolveStockQuantity(s.Stocks, s.Batches))
            .Map(d => d.IsInStock, s => ProductStockHelper.ComputeIsInStock(
                s.Availability,
                ProductStockHelper.ResolveStockQuantity(s.Stocks, s.Batches),
                s.Batches))
            .Map(d => d.CategoryName, s => s.Category != null ? s.Category.Name : null)
            .Map(d => d.BrandName, s => s.Brand != null ? s.Brand.Name : null)
            .Map(d => d.SupplierId, s => ResolveSupplierId(s))
            .Map(d => d.SupplierName, s => ResolveSupplierName(s))
            .Map(d => d.Images, s => s.Images.Where(i => !i.IsDeleted).Select(i => i.ImageUrl).ToList())
            .Map(d => d.CoverImage, s => s.Images.Where(i => !i.IsDeleted).OrderByDescending(i => i.IsPrimary).Select(i => i.ImageUrl).FirstOrDefault())
            .Map(d => d.Location, s => s.StorageLocationNote)
            .Map(d => d.ReorderLevel, s => s.Stocks.Any(st => !st.IsDeleted && st.ReorderThreshold > 0)
                ? (int?)s.Stocks.First(st => !st.IsDeleted && st.ReorderThreshold > 0).ReorderThreshold
                : s.ReorderLevel ?? (s.Stocks.Any(st => !st.IsDeleted) ? (int?)s.Stocks.First(st => !st.IsDeleted).ReorderThreshold : null))
            .Map(d => d.Stock, s => s.Stocks.Any(st => !st.IsDeleted)
                ? MapStockDto(s.Stocks.First(st => !st.IsDeleted), s)
                : BuildFallbackStockDto(s))
            .Map(d => d.Prices, s => s.Batches
                .Where(b => !b.IsDeleted)
                .OrderBy(b => b.EffectiveDate)
                .ThenBy(b => b.CreatedTime)
                .ThenBy(b => b.Id))
            .Map(d => d.AttributeValues, s => s.AttributeValues)
            .Map(d => d.Variants, s => s.VariantDefinitions)
            .Map(d => d.IntroSummary, s => ProductContentBlockHelper.BuildIntroSummary(s.ContentBlocks, s.Description))
            .Map(d => d.ContentBlocks, s => s.ContentBlocks
                .Where(block => !block.IsDeleted)
                .OrderBy(block => block.SortOrder)
                .ThenBy(block => block.Id))
            .Map(d => d.SalesUnit, s => string.IsNullOrWhiteSpace(s.SalesUnitMode) ? null : new SalesUnitConfigDto
            {
                Mode = s.SalesUnitMode!,
                WeightUnit = s.SalesUnitWeightUnit,
                PricePerWeightUnit = s.SalesUnitPricePerWeightUnit,
                PackWeight = s.SalesUnitPackWeight,
                PackLabel = s.SalesUnitPackLabel
            })
            .Map(d => d.Tags, s => s.Tags.Select(pt => pt.Tag != null ? pt.Tag.Name : pt.TagId.ToString()).ToList());

        config.NewConfig<ProductDimensions, DimensionDto>();
        config.NewConfig<ProductStock, StockDto>()
            .Map(d => d.SpaceName, s => s.Space != null ? s.Space.Name : null)
            .Map(d => d.ZoneName, s => s.Zone != null ? s.Zone.Name : null)
            .Map(d => d.ShelfCode, s => s.Shelf != null ? s.Shelf.Code : null)
            .Map(d => d.WarehouseName, s => s.Warehouse != null ? s.Warehouse.Name : null)
            .Map(d => d.Location, s => s.LocationNote)
            .Map(d => d.QuantityUnit, s => s.Product != null && !string.IsNullOrWhiteSpace(s.Product.QuantityUnit) ? s.Product.QuantityUnit : "piece");
        config.NewConfig<ProductInventoryBatch, BatchDto>()
            .Map(d => d.Id, s => (int)s.Id)
            .Map(d => d.Amount, s => s.SellingPrice);
        config.NewConfig<ProductAttribute, AttributeDto>();
        config.NewConfig<ProductAttributeValue, ProductAttributeValueDto>()
            .Map(d => d.AttributeCode, s => s.AttributeDefinition != null ? s.AttributeDefinition.Code : null)
            .Map(d => d.AttributeName, s => s.AttributeDefinition != null ? s.AttributeDefinition.Name : null)
            .Map(d => d.AttributeOptionIds, s => string.IsNullOrWhiteSpace(s.AttributeOptionIds) ? Array.Empty<int>() : System.Text.Json.JsonSerializer.Deserialize<int[]>(s.AttributeOptionIds));
        config.NewConfig<ProductVariantDefinition, VariantDto>();
        config.NewConfig<ProductVariantOption, VariantOptionDto>()
            .Map(d => d.Name, s => s.DisplayValue)
            .Map(d => d.Value, s => s.ActualValue);

        config.NewConfig<ProductAttribute, ProductAttributeDto>().TwoWays();
        config.NewConfig<ProductDimensions, ProductDimensionsDto>().TwoWays();
        config.NewConfig<ProductReview, ProductReviewDto>()
            .Map(d => d.ReviewDate, s => s.CreatedTime)
            .Map(d => d.ProductName, s => s.Product != null ? s.Product.Name : null);
        config.NewConfig<ProductReviewDto, ProductReview>()
            .Ignore(d => d.Product)
            .Ignore(d => d.User);
        config.NewConfig<ProductStock, ProductStockDto>();
        config.NewConfig<ProductStockDto, ProductStock>()
            .Ignore(d => d.Product);
        config.NewConfig<ProductVariant, ProductVariantDto>().TwoWays();
        config.NewConfig<ProductImage, ProductImageDto>().TwoWays();
        config.NewConfig<ProductContentBlock, ProductContentBlockDto>()
            .Map(d => d.Id, s => s.ClientId ?? s.Id.ToString())
            .Map(d => d.Image, s => s.ImageUrl)
            .Ignore(d => d.ImageUrl);
        config.NewConfig<ProductContentBlockDto, ProductContentBlock>()
            .Map(d => d.ClientId, s => s.Id)
            .Map(d => d.ImageUrl, s => s.Image)
            .Ignore(d => d.Id);
        config.NewConfig<ProductSupplier, ProductSupplierDto>().TwoWays();
        config.NewConfig<ProductTag, ProductTagDto>().TwoWays();
        config.NewConfig<ProductUnitPrice, ProductUnitPriceDto>();
        config.NewConfig<ProductUnitPriceDto, ProductUnitPrice>()
            .Ignore(d => d.Product);
    }

    private static int ResolveSupplierId(Product product) =>
        product.Suppliers?.FirstOrDefault(ps => !ps.IsDeleted)?.SupplierId ?? 0;

    private static string? ResolveSupplierName(Product product) =>
        product.Suppliers?.FirstOrDefault(ps => !ps.IsDeleted && ps.Supplier != null)?.Supplier?.Name;

    private static StockDto MapStockDto(ProductStock stock, Product product) => new()
    {
        Quantity = stock.Quantity,
        ReorderThreshold = stock.ReorderThreshold > 0 ? stock.ReorderThreshold : product.ReorderLevel,
        SpaceId = stock.SpaceId ?? product.SpaceId,
        SpaceName = stock.Space?.Name,
        ZoneId = stock.ZoneId ?? product.ZoneId,
        ZoneName = stock.Zone?.Name,
        ShelfId = stock.ShelfId ?? product.ShelfId,
        ShelfCode = stock.Shelf?.Code,
        WarehouseId = stock.WarehouseId,
        WarehouseName = stock.Warehouse?.Name,
        Location = !string.IsNullOrWhiteSpace(stock.LocationNote) ? stock.LocationNote : product.StorageLocationNote,
        QuantityUnit = !string.IsNullOrWhiteSpace(product.QuantityUnit) ? product.QuantityUnit : "piece"
    };

    private static StockDto? BuildFallbackStockDto(Product product)
    {
        if (!product.SpaceId.HasValue &&
            !product.ZoneId.HasValue &&
            !product.ShelfId.HasValue &&
            !product.ReorderLevel.HasValue &&
            string.IsNullOrWhiteSpace(product.QuantityUnit) &&
            string.IsNullOrWhiteSpace(product.StorageLocationNote))
        {
            return null;
        }

        return new StockDto
        {
            Quantity = 0,
            ReorderThreshold = product.ReorderLevel,
            SpaceId = product.SpaceId,
            ZoneId = product.ZoneId,
            ShelfId = product.ShelfId,
            Location = product.StorageLocationNote,
            QuantityUnit = !string.IsNullOrWhiteSpace(product.QuantityUnit) ? product.QuantityUnit : "piece"
        };
    }
}
