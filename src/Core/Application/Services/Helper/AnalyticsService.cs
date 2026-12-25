using Microsoft.Extensions.Caching.Memory;

namespace Application.Services;

/// <summary>Read-only admin analytics assembled from SQL-scoped projections with short L1 caching.</summary>
public sealed class AnalyticsService : IAnalyticsService
{
    private static readonly TimeSpan OverviewCacheTtl = TimeSpan.FromSeconds(60);

    private readonly IUnitOfWork _unitOfWork;
    private readonly IMemoryCache? _memoryCache;

    public AnalyticsService(IUnitOfWork unitOfWork, IMemoryCache? memoryCache = null)
    {
        _unitOfWork = unitOfWork;
        _memoryCache = memoryCache;
    }

    public async Task<AnalyticsOverviewDto> GetOverviewAsync(AnalyticsQueryDto query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var range = AnalyticsRange.Parse(query.Range);
        var cacheKey = $"analytics:overview:{range.Value}:{query.CategoryId?.ToString() ?? "all"}:{query.BrandId?.ToString() ?? "all"}";
        if (_memoryCache != null && _memoryCache.TryGetValue<AnalyticsOverviewDto>(cacheKey, out var cached) && cached != null)
        {
            return cached;
        }

        var now = DateTime.UtcNow;
        var (start, end) = range.Bounds(now);
        var previousStart = start - (end - start);

        var orders = await _unitOfWork.Orders
            .GetAll(o => !o.IsDeleted && o.CreatedTime >= previousStart && o.CreatedTime < end)
            .AsNoTracking()
            .Select(o => new OrderSnapshot(
                o.Id,
                o.CustomerId,
                o.CreatedTime,
                o.Status,
                o.DiscountAmount,
                o.Items.Select(i => new OrderItemSnapshot(
                    i.OrderId,
                    i.ProductId,
                    i.Product != null ? i.Product.Name : string.Empty,
                    i.Product != null ? i.Product.CategoryId : 0,
                    i.Product != null && i.Product.Category != null ? i.Product.Category.Name : "Uncategorized",
                    i.Product != null ? i.Product.BrandId : 0,
                    i.Product != null && i.Product.Brand != null ? i.Product.Brand.Name : "Unbranded",
                    i.Quantity,
                    i.UnitPrice,
                    i.DiscountedPrice)).ToList()))
            .ToListAsync(cancellationToken);

        var products = await _unitOfWork.Products
            .GetAll(p => !p.IsDeleted)
            .AsNoTracking()
            .Select(p => new ProductSnapshot(
                p.Id,
                p.IsActive,
                p.CategoryId,
                p.BrandId,
                p.Brand != null ? p.Brand.Name : "Unbranded",
                p.Batches.Where(b => !b.IsDeleted).Sum(b => (int?)(b.Quantity - b.SoldQuantity)) ?? 0,
                p.Batches
                    .Where(b => !b.IsDeleted)
                    .OrderByDescending(b => b.EffectiveDate)
                    .Select(b => (decimal?)b.CostPrice)
                    .FirstOrDefault() ?? 0m,
                p.Suppliers
                    .Where(ps => !ps.IsDeleted && ps.Supplier != null)
                    .Select(ps => new SupplierRef(ps.SupplierId, ps.Supplier.Name))
                    .ToList()))
            .ToListAsync(cancellationToken);

        var costByProductId = products.ToDictionary(p => p.Id, p => p.LatestCostPrice);

        var orderIds = orders.Select(o => o.Id).ToList();
        var payments = orderIds.Count == 0
            ? new List<PaymentSnapshot>()
            : await _unitOfWork.Payments
                .GetAll(p => !p.IsDeleted && p.Status == PaymentStatus.Completed && orderIds.Contains(p.OrderId))
                .AsNoTracking()
                .Select(p => new PaymentSnapshot(p.OrderId, p.Method, p.Amount))
                .ToListAsync(cancellationToken);

        var paidOrderIds = payments
            .Where(p => !string.IsNullOrWhiteSpace(p.OrderId))
            .Select(p => p.OrderId)
            .ToHashSet(StringComparer.Ordinal);

        var filtered = FilterOrders(orders, start, end, query).ToList();
        var previous = FilterOrders(orders, previousStart, start, query).ToList();
        var reportOrders = filtered.Where(IsReportable).ToList();
        var previousReportOrders = previous.Where(IsReportable).ToList();
        var revenueOrders = reportOrders.Where(order => RecognizesRevenue(order, paidOrderIds)).ToList();
        var previousRevenueOrders = previousReportOrders.Where(order => RecognizesRevenue(order, paidOrderIds)).ToList();

        var revenue = revenueOrders.Sum(order => Total(order, query));
        var previousRevenue = previousRevenueOrders.Sum(order => Total(order, query));
        var customers = reportOrders.Select(order => order.CustomerId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Count();
        var previousCustomers = previousReportOrders.Select(order => order.CustomerId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Count();
        var activeProducts = products.Count(product => product.IsActive && Matches(product, query));
        var returns = filtered.Count(IsReturn);
        var previousReturns = previous.Count(IsReturn);
        var average = revenueOrders.Count == 0 ? 0m : revenue / revenueOrders.Count;
        var previousAverage = previousRevenueOrders.Count == 0 ? 0m : previousRevenue / previousRevenueOrders.Count;
        var target = previousRevenue <= 0m ? revenue : previousRevenue * 1.10m;
        var labels = range.Buckets(start, end).ToList();

        var sales = labels.Select(bucket =>
        {
            var bucketOrders = FilterOrders(revenueOrders, bucket.Start, bucket.End, query).ToList();
            var bucketRevenue = bucketOrders.Sum(order => Total(order, query));
            var cost = bucketOrders.SelectMany(order => MatchingItems(order, query)).Sum(item => Cost(item, costByProductId));
            return new SalesPointDto(bucket.Name, bucketRevenue, bucketOrders.Count, bucketRevenue - cost);
        }).ToList();

        var revenueComparison = labels.Select(bucket => new RevenueComparisonPointDto(
            bucket.Name,
            FilterOrders(revenueOrders, bucket.Start, bucket.End, query).Sum(order => Total(order, query)),
            FilterOrders(previousRevenueOrders, bucket.Start - (end - start), bucket.End - (end - start), query).Sum(order => Total(order, query))))
            .ToList();

        var profitMargin = labels.Select(bucket =>
        {
            var bucketOrders = FilterOrders(revenueOrders, bucket.Start, bucket.End, query).ToList();
            var bucketRevenue = bucketOrders.Sum(order => Total(order, query));
            var cost = bucketOrders.SelectMany(order => MatchingItems(order, query)).Sum(item => Cost(item, costByProductId));
            return new ProfitMarginPointDto(bucket.Name, bucketRevenue == 0m ? 0m : Math.Round((bucketRevenue - cost) / bucketRevenue * 100m, 2), bucketRevenue, cost);
        }).ToList();

        var growth = labels.Select(bucket =>
        {
            var bucketOrders = FilterOrders(reportOrders, bucket.Start, bucket.End, query).ToList();
            return new GrowthTrendPointDto(
                bucket.Name,
                bucketOrders.Where(order => RecognizesRevenue(order, paidOrderIds)).Sum(order => Total(order, query)),
                bucketOrders.Count,
                bucketOrders.Select(order => order.CustomerId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Count());
        }).ToList();

        var sold = revenueOrders.SelectMany(order => MatchingItems(order, query)).ToList();
        var overview = new AnalyticsOverviewDto
        {
            Kpis = new AnalyticsKpisDto
            {
                Revenue = revenue,
                Orders = reportOrders.Count,
                Customers = customers,
                AvgOrder = average,
                ActiveProducts = activeProducts,
                ConversionRate = 0,
                ReturnRate = Percent(returns, filtered.Count),
                TargetAchievement = Percent(revenue, target),
                RevenueChange = Change(revenue, previousRevenue),
                OrdersChange = Change(reportOrders.Count, previousReportOrders.Count),
                CustomersChange = Change(customers, previousCustomers),
                AvgOrderChange = Change(average, previousAverage),
                ActiveProductsChange = 0,
                ConversionRateChange = 0,
                ReturnRateChange = Change(Percent(returns, filtered.Count), Percent(previousReturns, previous.Count)),
                TargetAchievementChange = 0
            },
            Sales = sales,
            RevenueComparison = revenueComparison,
            ProfitMargin = profitMargin,
            GrowthTrend = growth,
            CategoryDistribution = sold.GroupBy(item => item.CategoryName).Select(group => new NamedValueDto(group.Key, group.Sum(ItemTotal))).OrderByDescending(item => item.Value).ToList(),
            TopProducts = sold.GroupBy(item => item.ProductName).Select(group => new TopProductDto(group.Key, group.Sum(ItemTotal), group.Sum(item => item.Quantity))).OrderByDescending(item => item.Sales).Take(10).ToList(),
            BrandPerformance = sold.GroupBy(item => item.BrandName).Select(group => new BrandPerformanceDto(group.Key, group.Sum(ItemTotal), group.Select(item => item.OrderId).Distinct(StringComparer.Ordinal).Count(), products.Count(product => product.BrandName == group.Key))).OrderByDescending(item => item.Sales).ToList(),
            SupplierStats = SupplierStats(products, sold),
            InventoryStatus = Inventory(products, query),
            OrdersHeatmap = Heatmap(reportOrders),
            CustomerSegments = Segments(reportOrders),
            OrderStatus = filtered.GroupBy(order => order.Status.ToString()).Select(group => new NamedValueDto(group.Key, group.Count())).OrderByDescending(item => item.Value).ToList(),
            ReturnRate = ReturnRates(filtered),
            MonthlyTargets = [new TargetRowDto("Revenue", revenue, target, "currency")],
            PaymentMethods = PaymentMethods(payments, reportOrders.Select(order => order.Id)),
            UpdatedAt = now
        };

        _memoryCache?.Set(cacheKey, overview, OverviewCacheTtl);
        return overview;
    }

    private sealed record OrderSnapshot(string Id, string CustomerId, DateTime CreatedTime, OrderStatus Status, decimal DiscountAmount, List<OrderItemSnapshot> Items);
    private sealed record OrderItemSnapshot(string OrderId, long ProductId, string ProductName, int CategoryId, string CategoryName, int BrandId, string BrandName, decimal Quantity, decimal UnitPrice, decimal DiscountedPrice);
    private sealed record SupplierRef(int Id, string Name);
    private sealed record ProductSnapshot(long Id, bool IsActive, int CategoryId, int BrandId, string BrandName, int StockQuantity, decimal LatestCostPrice, List<SupplierRef> Suppliers);
    private sealed record PaymentSnapshot(string OrderId, PaymentMethod Method, decimal Amount);

    private static IEnumerable<OrderSnapshot> FilterOrders(IEnumerable<OrderSnapshot> orders, DateTime start, DateTime end, AnalyticsQueryDto query) =>
        orders.Where(order => order.CreatedTime >= start && order.CreatedTime < end &&
            (query.CategoryId is null || MatchingItems(order, query).Any()) &&
            (query.BrandId is null || MatchingItems(order, query).Any()));

    private static IEnumerable<OrderItemSnapshot> MatchingItems(OrderSnapshot order, AnalyticsQueryDto query) =>
        order.Items.Where(item => Matches(item, query));

    private static bool Matches(OrderItemSnapshot item, AnalyticsQueryDto query) =>
        (query.CategoryId is null || item.CategoryId == query.CategoryId) && (query.BrandId is null || item.BrandId == query.BrandId);

    private static bool Matches(ProductSnapshot product, AnalyticsQueryDto query) =>
        (query.CategoryId is null || product.CategoryId == query.CategoryId) && (query.BrandId is null || product.BrandId == query.BrandId);

    private static bool IsReportable(OrderSnapshot order) => order.Status is not (OrderStatus.Cancelled or OrderStatus.Rejected);
    private static bool IsReturn(OrderSnapshot order) => order.Status is OrderStatus.Returned or OrderStatus.PartiallyReturned;
    private static bool RecognizesRevenue(OrderSnapshot order, ISet<string> paidOrderIds) =>
        !IsReturn(order) && (order.Status is OrderStatus.Completed or OrderStatus.Delivered || paidOrderIds.Contains(order.Id));

    private static decimal Total(OrderSnapshot order, AnalyticsQueryDto query)
    {
        var allItemsTotal = order.Items.Sum(ItemTotal);
        var matchingItemsTotal = MatchingItems(order, query).Sum(ItemTotal);
        if (allItemsTotal == 0m || matchingItemsTotal == 0m)
            return 0m;

        return Math.Max(0m, matchingItemsTotal - order.DiscountAmount * matchingItemsTotal / allItemsTotal);
    }

    private static decimal ItemTotal(OrderItemSnapshot item) => item.Quantity * (item.DiscountedPrice > 0m ? item.DiscountedPrice : item.UnitPrice);
    private static decimal Cost(OrderItemSnapshot item, IReadOnlyDictionary<long, decimal> costByProductId) =>
        item.Quantity * (costByProductId.TryGetValue(item.ProductId, out var cost) ? cost : 0m);
    private static decimal Percent(decimal numerator, decimal denominator) => denominator == 0m ? 0m : Math.Round(numerator / denominator * 100m, 2);
    private static decimal Change(decimal current, decimal previous) => previous == 0m ? (current == 0m ? 0m : 100m) : Math.Round((current - previous) / previous * 100m, 2);

    private static List<SupplierStatDto> SupplierStats(IEnumerable<ProductSnapshot> products, IEnumerable<OrderItemSnapshot> sold) => products
        .SelectMany(product => product.Suppliers.Select(supplier => new { product.Id, Supplier = supplier }))
        .GroupBy(item => item.Supplier.Id)
        .Select(group =>
        {
            var supplierName = group.First().Supplier.Name;
            var productIds = group.Select(item => item.Id).ToHashSet();
            var rows = sold.Where(item => productIds.Contains(item.ProductId)).ToList();
            var sales = rows.Sum(ItemTotal);
            return new SupplierStatDto(group.Key.ToString(), supplierName, productIds.Count, sales, rows.Select(item => item.OrderId).Distinct(StringComparer.Ordinal).Count(), sales, "neutral");
        })
        .OrderByDescending(item => item.TotalSales)
        .ToList();

    private static List<NamedValueDto> Inventory(IEnumerable<ProductSnapshot> products, AnalyticsQueryDto query)
    {
        var filtered = products.Where(product => Matches(product, query)).ToList();
        return
        [
            new("InStock", filtered.Count(p => p.StockQuantity > ProductCardQueryHelper.DefaultLowStockThreshold)),
            new("LowStock", filtered.Count(p => p.StockQuantity is > 0 and <= ProductCardQueryHelper.DefaultLowStockThreshold)),
            new("OutOfStock", filtered.Count(p => p.StockQuantity <= 0))
        ];
    }

    private static List<HeatmapRowDto> Heatmap(IEnumerable<OrderSnapshot> orders) =>
        Enumerable.Range(0, 7)
            .Select(day => new HeatmapRowDto(
                ((DayOfWeek)day).ToString(),
                Enumerable.Range(0, 8)
                    .Select(hour => orders.Count(order => (int)order.CreatedTime.DayOfWeek == day && order.CreatedTime.Hour >= hour * 3 && order.CreatedTime.Hour < hour * 3 + 3))
                    .ToList()))
            .ToList();

    private static List<CustomerSegmentStatDto> Segments(IEnumerable<OrderSnapshot> orders)
    {
        var counts = orders
            .Where(order => !string.IsNullOrWhiteSpace(order.CustomerId))
            .GroupBy(order => order.CustomerId)
            .Select(group => group.Count())
            .ToList();

        return
        [
            new("New", counts.Count(c => c == 1)),
            new("Returning", counts.Count(c => c is > 1 and <= 5)),
            new("Loyal", counts.Count(c => c > 5))
        ];
    }

    private static List<ReturnRateRowDto> ReturnRates(IEnumerable<OrderSnapshot> orders) =>
        orders
            .SelectMany(order => order.Items.Select(item => new { Item = item, Returned = IsReturn(order) }))
            .GroupBy(item => item.Item.CategoryName)
            .Select(group => new ReturnRateRowDto(group.Key, Percent(group.Count(item => item.Returned), group.Count()), group.Count(item => item.Returned)))
            .OrderByDescending(item => item.Rate)
            .ToList();

    private static List<NamedValueDto> PaymentMethods(IEnumerable<PaymentSnapshot> payments, IEnumerable<string> orderIds)
    {
        var ids = orderIds.ToHashSet(StringComparer.Ordinal);
        return payments
            .Where(payment => ids.Contains(payment.OrderId))
            .GroupBy(payment => payment.Method.ToString())
            .Select(group => new NamedValueDto(group.Key, group.Sum(payment => payment.Amount)))
            .OrderByDescending(item => item.Value)
            .ToList();
    }
}

internal sealed class AnalyticsRange
{
    public string Value { get; }
    private AnalyticsRange(string value) => Value = value;

    public static AnalyticsRange Parse(string? value) => value?.ToLowerInvariant() switch
    {
        "daily" or "weekly" or "monthly" or "yearly" => new AnalyticsRange(value.ToLowerInvariant()),
        _ => new AnalyticsRange("monthly")
    };

    public (DateTime Start, DateTime End) Bounds(DateTime now) => Value switch
    {
        "daily" => (now.Date, now.Date.AddDays(1)),
        "weekly" => (now.Date.AddDays(-6), now.Date.AddDays(1)),
        "yearly" => (new DateTime(now.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(now.Year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        _ => (new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1))
    };

    public IEnumerable<(string Name, DateTime Start, DateTime End)> Buckets(DateTime start, DateTime end)
    {
        var count = Value == "daily" ? 8 : Value == "weekly" ? 7 : Value == "monthly" ? 4 : 12;
        var span = (end - start).Ticks / count;
        for (var i = 0; i < count; i++)
        {
            var bucketStart = start.AddTicks(span * i);
            yield return (bucketStart.ToString(Value == "yearly" ? "MMM" : "MM/dd"), bucketStart, i == count - 1 ? end : start.AddTicks(span * (i + 1)));
        }
    }
}
