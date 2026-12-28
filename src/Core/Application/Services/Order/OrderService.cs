using System.Text.Json;
using Application.Common;
using Application.Configuration;
using Domain.ValueObjects;
using Microsoft.Extensions.Options;

namespace Application.Services;

public class OrderService : IOrderService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRedisCacheService _cacheService;
    private readonly IBasketService _basketService;
    private readonly IMapper _mapper;
    private readonly IFinanceService _financeService;
    private readonly IPaymentService? _paymentService;
    private readonly PaymentGatewaysOptions _gatewayOptions;
    private readonly IPromotionService? _promotionService;
    private readonly ICurrentUserService? _currentUserService;

    public OrderService(IUnitOfWork unitOfWork,
        IBasketService basketService,
        IMapper mapper,
        IRedisCacheService cacheService,
        IFinanceService financeService,
        IPaymentService? paymentService = null,
        IOptions<PaymentGatewaysOptions>? gatewayOptions = null,
        IPromotionService? promotionService = null,
        ICurrentUserService? currentUserService = null)
    {
        _unitOfWork = unitOfWork;
        _basketService = basketService;
        _cacheService = cacheService;
        _mapper = mapper;
        _financeService = financeService;
        _paymentService = paymentService;
        _gatewayOptions = gatewayOptions?.Value ?? new PaymentGatewaysOptions();
        _promotionService = promotionService;
        _currentUserService = currentUserService;
    }

    public async Task<OrderDto> CreateStorefrontOrderAsync(CreateStorefrontOrderRequest request)
    {
        var checkout = await CreateStorefrontOrderCheckoutAsync(request);
        return checkout.Order;
    }

    public async Task<StorefrontOrderResponseDto> CreateStorefrontOrderCheckoutAsync(
        CreateStorefrontOrderRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateStorefrontOrderRequest(request);

        var coordinates = ResolveCoordinates(
            (request.ShippingLatitude, request.ShippingLongitude),
            (request.Latitude, request.Longitude),
            (request.Coordinates?.Latitude, request.Coordinates?.Longitude),
            (request.ShippingAddressDetails?.Latitude, request.ShippingAddressDetails?.Longitude),
            (request.ShippingAddressDetails?.Coordinates?.Latitude, request.ShippingAddressDetails?.Coordinates?.Longitude));

        var shippingAddress = CreateShippingAddress(
            request.ShippingAddressDetails,
            fallbackAddressLine1: request.ShippingAddress,
            fallbackStreet: request.Street,
            fallbackCity: request.City,
            fallbackState: request.State ?? request.Province,
            fallbackPostalCode: request.PostalCode,
            fallbackCountry: request.Country,
            coordinates: coordinates);

        var method = ParsePaymentMethod(request.PaymentMethod);
        var isOnlineGateway = method == PaymentMethod.OnlineGateway;
        var reservationMinutes = _gatewayOptions.ReservationMinutes > 0 ? _gatewayOptions.ReservationMinutes : 15;
        var expiresAt = isOnlineGateway ? DateTime.UtcNow.AddMinutes(reservationMinutes) : (DateTime?)null;

        if (request.Items.Count > 0)
        {
            await _financeService.EnsureDefaultsAsync();
        }

        var (order, createdPaymentId) = await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var resolved = await ResolveOrderContextAsync(OrderChannel.Online, request.BranchId, registerId: null, cashierShiftId: null, ct);
            var catalogPrices = await LoadCatalogPricesAsync(request.Items.Select(i => i.ProductId), ct);

            // Always ignore client-supplied item.Price on storefront orders; resolve strictly from DB.
            var resolvedItems = new List<OrderItem>(request.Items.Count);
            foreach (var item in request.Items)
            {
                if (!catalogPrices.TryGetValue(item.ProductId, out var entry) || !entry.Product.IsActive)
                {
                    throw new InvalidOperationException($"Product ID {item.ProductId} is unavailable.");
                }
                if (entry.UnitPrice <= 0m)
                {
                    throw new InvalidOperationException($"Product ID {item.ProductId} has no valid catalog price.");
                }

                resolvedItems.Add(new OrderItem
                {
                    ProductId = item.ProductId,
                    Quantity = item.Quantity,
                    UnitPrice = entry.UnitPrice
                });
            }

            var orderEntity = new Order
            {
                Id = Guid.NewGuid().ToString(),
                CustomerId = request.UserId.Trim(),
                CreatedTime = DateTime.UtcNow,
                Status = isOnlineGateway ? OrderStatus.PendingPayment : OrderStatus.Pending,
                Source = OrderSource.Storefront,
                Channel = resolved.Channel,
                BranchId = resolved.BranchId,
                RegisterId = resolved.RegisterId,
                CashierShiftId = resolved.CashierShiftId,
                Notes = request.Notes?.Trim() ?? string.Empty,
                RowVersion = Array.Empty<byte>(),
                ShippingAddress = shippingAddress,
                ShippingLatitude = coordinates?.Latitude,
                ShippingLongitude = coordinates?.Longitude,
                Items = resolvedItems
            };

            var storefrontPromoCode = !string.IsNullOrWhiteSpace(request.DiscountCode)
                ? request.DiscountCode
                : request.PromotionCode;
            if (!string.IsNullOrWhiteSpace(storefrontPromoCode))
            {
                await ApplyPromotionCodeAsync(orderEntity, storefrontPromoCode, ct);
            }

            await ComputeOrderTaxAndShippingAsync(
                orderEntity,
                request.TaxRate,
                request.ShippingAmount,
                ct,
                request.ShippingMethod,
                enforceFreeThresholdWithoutMethod: true);

            var finalTotal = Math.Max(0m, orderEntity.FinalAmount);
            var paymentId = Guid.NewGuid().ToString();
            var isZeroTotalGatewayOrder = isOnlineGateway && finalTotal == 0m;
            if (isZeroTotalGatewayOrder)
            {
                orderEntity.Status = OrderStatus.Processing;
                orderEntity.PaymentDate = DateTime.UtcNow;
            }

            orderEntity.Payments = new List<Payment>
            {
                new()
                {
                    Id = paymentId,
                    Amount = FinanceMoney.Normalize(finalTotal, FinanceMoney.CanonicalCurrency),
                    Method = method,
                    Provider = isOnlineGateway ? ResolvePaymentProvider(request.Provider) : PaymentProvider.None,
                    Status = isZeroTotalGatewayOrder ? PaymentStatus.Completed : PaymentStatus.Pending,
                    PaymentDate = DateTime.UtcNow,
                    ExpiresAt = isZeroTotalGatewayOrder ? null : expiresAt,
                    VerifiedAt = isZeroTotalGatewayOrder ? DateTime.UtcNow : null,
                    TransactionId = string.Empty,
                    FinanceAccountId = resolved.DefaultFinanceAccountId ?? string.Empty,
                    BranchId = resolved.BranchId ?? string.Empty,
                    RowVersion = Array.Empty<byte>()
                }
            };

            var cogsAmount = await DeductInventoryForOrderAsync(orderEntity.Items);
            await _unitOfWork.Orders.AddAsync(orderEntity);
            await _unitOfWork.SaveChangesAsync();

            if (cogsAmount > 0m)
            {
                await _financeService.RecordInventoryCogsAsync(new RecordInventoryCogsDto
                {
                    OrderId = orderEntity.Id,
                    Amount = cogsAmount,
                    Currency = FinanceMoney.CanonicalCurrency,
                    BranchId = resolved.BranchId,
                    Description = $"COGS for storefront order {orderEntity.Id}",
                    AccountingDate = orderEntity.CreatedTime
                }, ct);
            }

            return (orderEntity, paymentId);
        }, cancellationToken);

        string? paymentUrl = null;
        string? authority = null;
        var finalOrderAmount = Math.Max(0m, order.FinalAmount);
        if (isOnlineGateway && finalOrderAmount > 0m && _paymentService is not null)
        {
            var customer = await _unitOfWork.Users.GetByIdAsync(request.UserId.Trim());
            var session = await _paymentService.InitiateExistingPaymentAsync(
                order.Id,
                createdPaymentId,
                request.Provider,
                customer?.Email,
                customer?.PhoneNumber,
                cancellationToken);
            paymentUrl = session.PaymentUrl;
            authority = session.Authority;
            expiresAt = session.ExpiresAt;
        }

        var orderDto = _mapper.Map<OrderDto>(order);
        await _cacheService.SetCachedDataAsync(order.Id, orderDto, TimeSpan.FromHours(3));

        // For online gateway orders with a positive balance, keep the basket intact until callback verification succeeds.
        if (!isOnlineGateway || finalOrderAmount == 0m)
        {
            await _basketService.ClearBasketAsync(request.UserId);
        }

        return new StorefrontOrderResponseDto
        {
            Order = orderDto,
            PaymentUrl = paymentUrl,
            Authority = authority,
            ExpiresAt = expiresAt,
            IsShippingFreightCollect = ShippingCalculator.IsFreightCollect(request.ShippingMethod)
        };
    }

    public async Task<OrderDto> CreateManualOrderAsync(CreateManualOrderRequest request)
    {
        ValidateManualOrderRequest(request);

        var coordinates = ResolveCoordinates(
            (request.CustomerLatitude, request.CustomerLongitude),
            (request.ShippingLatitude, request.ShippingLongitude),
            (request.Coordinates?.Latitude, request.Coordinates?.Longitude),
            (request.ShippingAddress?.Latitude, request.ShippingAddress?.Longitude),
            (request.ShippingAddress?.Coordinates?.Latitude, request.ShippingAddress?.Coordinates?.Longitude));

        await _financeService.EnsureDefaultsAsync();

        var order = await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var channel = ResolveOrderChannel(request.Channel, request.RegisterId);
            var resolved = await ResolveOrderContextAsync(channel, request.BranchId, request.RegisterId, request.CashierShiftId, ct);
            var customerId = await ResolveCustomerAsync(request, coordinates);
            var subtotal = request.Items.Sum(i => i.TotalPrice > 0 ? i.TotalPrice : i.Quantity * i.UnitPrice);
            var paid = request.Payments.Where(p => !IsCredit(p.Method)).Sum(p => p.Amount);

            var shippingAddress = CreateShippingAddress(
                request.ShippingAddress,
                fallbackAddressLine1: request.CustomerAddress,
                coordinates: coordinates);

            var catalogPrices = await LoadCatalogPricesAsync(request.Items.Select(i => i.ProductId), ct);
            var orderId = Guid.NewGuid().ToString();
            var priceOverrideAudits = new List<FinancialAuditLog>();
            var manualOrderItems = new List<OrderItem>(request.Items.Count);
            bool? canOverridePrice = null;

            foreach (var i in request.Items)
            {
                if (!catalogPrices.TryGetValue(i.ProductId, out var entry))
                {
                    throw new InvalidOperationException($"Product ID {i.ProductId} was not found.");
                }

                var catalogPrice = entry.UnitPrice;
                var requestedPrice = i.UnitPrice > 0m
                    ? FinanceMoney.Normalize(i.UnitPrice, FinanceMoney.CanonicalCurrency)
                    : catalogPrice;

                decimal effectiveUnitPrice;
                if (catalogPrice <= 0m)
                {
                    if (requestedPrice <= 0m)
                    {
                        throw new InvalidOperationException($"Product ID {i.ProductId} has no valid catalog price.");
                    }

                    canOverridePrice ??= await HasOverridePricePermissionAsync(ct);
                    if (!canOverridePrice.Value)
                    {
                        throw new UnauthorizedAccessException($"Setting a manual price for product ID {i.ProductId} requires '{PermissionCatalog.OrdersOverridePrice}' permission.");
                    }

                    effectiveUnitPrice = requestedPrice;
                    priceOverrideAudits.Add(BuildPriceOverrideAuditLog(orderId, i.ProductId, i.Quantity, 0m, effectiveUnitPrice));
                }
                else if (requestedPrice != catalogPrice)
                {
                    canOverridePrice ??= await HasOverridePricePermissionAsync(ct);
                    if (!canOverridePrice.Value)
                    {
                        throw new UnauthorizedAccessException($"Overriding catalog price for product ID {i.ProductId} requires '{PermissionCatalog.OrdersOverridePrice}' permission.");
                    }

                    effectiveUnitPrice = requestedPrice;
                    priceOverrideAudits.Add(BuildPriceOverrideAuditLog(orderId, i.ProductId, i.Quantity, catalogPrice, effectiveUnitPrice));
                }
                else
                {
                    effectiveUnitPrice = catalogPrice;
                }

                manualOrderItems.Add(new OrderItem
                {
                    ProductId = i.ProductId,
                    Quantity = i.Quantity,
                    UnitPrice = effectiveUnitPrice,
                    DiscountedPrice = 0,
                    SaleUnit = i.SaleUnit,
                    WeightUnit = i.WeightUnit,
                    SpaceId = i.SpaceId,
                    SpaceName = i.SpaceName,
                    ZoneId = i.ZoneId,
                    ZoneName = i.ZoneName,
                    ShelfId = i.ShelfId,
                    ShelfCode = i.ShelfCode,
                    SerialNumber = NormalizeOptionalText(i.SerialNumber),
                    BatchCode = NormalizeOptionalText(i.BatchCode)
                });
            }

            var orderEntity = new Order
            {
                Id = orderId,
                CustomerId = customerId,
                CreatedTime = DateTime.UtcNow,
                Source = ResolveOrderSource(request.Channel),
                Channel = resolved.Channel,
                BranchId = resolved.BranchId,
                RegisterId = resolved.RegisterId,
                CashierShiftId = resolved.CashierShiftId,
                DiscountAmount = request.DiscountAmount,
                Notes = request.Notes?.Trim() ?? string.Empty,
                RowVersion = Array.Empty<byte>(),
                ShippingAddress = shippingAddress,
                ShippingLatitude = coordinates?.Latitude,
                ShippingLongitude = coordinates?.Longitude,
                Items = manualOrderItems,
                Payments = request.Payments.Select(p => new Payment
                {
                    Id = Guid.NewGuid().ToString(),
                    Amount = p.Amount,
                    Method = MapPaymentMethod(p.Method),
                    Status = p.Status,
                    TransactionId = NormalizeTransactionId(p.GatewayTxnId),
                    DueDate = p.DueDate,
                    FinanceAccountId = ResolvePaymentAccountId(p.FinanceAccountId, resolved.DefaultFinanceAccountId),
                    BranchId = ResolvePaymentBranchId(p.BranchId, resolved.BranchId),
                    PaymentDate = DateTime.UtcNow,
                    RowVersion = Array.Empty<byte>()
                }).ToList()
            };

            var manualPromoCode = !string.IsNullOrWhiteSpace(request.DiscountCode)
                ? request.DiscountCode
                : request.PromotionCode;
            if (!string.IsNullOrWhiteSpace(manualPromoCode))
            {
                await ApplyPromotionCodeAsync(orderEntity, manualPromoCode, ct);
            }

            await ComputeOrderTaxAndShippingAsync(
                orderEntity,
                request.TaxRate,
                request.ShippingAmount,
                ct,
                request.ShippingMethod,
                enforceFreeThresholdWithoutMethod: false);

            var finalTotal = orderEntity.FinalAmount;
            orderEntity.Status = paid >= finalTotal ? OrderStatus.Processing : OrderStatus.Pending;

            var cogsAmount = await DeductInventoryForOrderAsync(orderEntity.Items);
            await _unitOfWork.Orders.AddAsync(orderEntity);
            foreach (var auditLog in priceOverrideAudits)
            {
                await _unitOfWork.Finance.AddAuditLogAsync(auditLog, ct);
            }
            await _unitOfWork.SaveChangesAsync();
            await SyncPaymentsToFinanceAsync(orderEntity, resolved, ct);

            if (cogsAmount > 0m)
            {
                await _financeService.RecordInventoryCogsAsync(new RecordInventoryCogsDto
                {
                    OrderId = orderEntity.Id,
                    Amount = cogsAmount,
                    Currency = FinanceMoney.CanonicalCurrency,
                    BranchId = ResolveOrderBranchId(orderEntity),
                    Description = $"COGS for order {orderEntity.Id}",
                    AccountingDate = orderEntity.CreatedTime
                }, ct);
            }

            return orderEntity;
        });

        var orderDto = _mapper.Map<OrderDto>(order);
        await _cacheService.SetCachedDataAsync(order.Id, orderDto, TimeSpan.FromHours(3));
        return orderDto;
    }

    public async Task<OrderDto> GetOrderByIdAsync(string orderId) => _mapper.Map<OrderDto>(await LoadOrderAsync(orderId));

    public async Task<OrderDto> GetOrderAsync(string userId, string orderId)
    {
        var order = await _unitOfWork.Orders.GetByUserIdAndOrderIdAsync(userId, orderId) ?? throw new KeyNotFoundException($"Order with ID {orderId} for user {userId} not found.");
        return _mapper.Map<OrderDto>(order);
    }

    public async Task<IEnumerable<OrderDto>> GetUserOrdersAsync(string userId) => _mapper.Map<IEnumerable<OrderDto>>(await _unitOfWork.Orders.GetByUserIdAsync(userId));
    public async Task<IEnumerable<OrderDto>> GetOrdersByUserIdAsync(string userId) => await GetUserOrdersAsync(userId);
    public async Task<IEnumerable<OrderDto>> ListOrdersAsync() => _mapper.Map<IEnumerable<OrderDto>>(await _unitOfWork.Orders.GetAllAsync(q => q.Include(o => o.Customer).Include(o => o.Items).ThenInclude(i => i.Product).Include(o => o.Payments)));

    public async Task<OrderPagedResultDto> ListOrdersPagedAsync(
        OrderQueryParams query,
        CancellationToken cancellationToken = default)
    {
        query ??= new OrderQueryParams();
        var page = query.ResolvedPage;
        var pageSize = query.ResolvedPageSize;

        var baseQuery = _unitOfWork.Orders
            .GetAll(o => !o.IsDeleted)
            .AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var status = ParseOrderStatusFilter(query.Status);
            baseQuery = baseQuery.Where(o => o.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query.BranchId))
        {
            var branchId = query.BranchId.Trim();
            baseQuery = baseQuery.Where(o => o.BranchId == branchId);
        }

        if (query.From.HasValue)
        {
            var from = query.From.Value;
            baseQuery = baseQuery.Where(o => o.CreatedTime >= from);
        }

        if (query.To.HasValue)
        {
            var to = query.To.Value;
            if (to.TimeOfDay == TimeSpan.Zero)
            {
                var toExclusive = to.Date.AddDays(1);
                baseQuery = baseQuery.Where(o => o.CreatedTime < toExclusive);
            }
            else
            {
                baseQuery = baseQuery.Where(o => o.CreatedTime <= to);
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim().ToLower();
            baseQuery = baseQuery.Where(o =>
                o.Id.ToLower().Contains(search) ||
                (o.Customer != null && (
                    (o.Customer.FirstName != null && o.Customer.FirstName.ToLower().Contains(search)) ||
                    (o.Customer.LastName != null && o.Customer.LastName.ToLower().Contains(search)) ||
                    (o.Customer.PhoneNumber != null && o.Customer.PhoneNumber.ToLower().Contains(search)) ||
                    (o.Customer.Email != null && o.Customer.Email.ToLower().Contains(search)))) ||
                (o.AppliedPromotionCode != null && o.AppliedPromotionCode.ToLower().Contains(search)) ||
                o.Items.Any(i => i.Product != null && i.Product.Name != null && i.Product.Name.ToLower().Contains(search)));
        }

        // Compute channel tab counts over the filtered query (before channel filter) in a single grouped query.
        var channelGroups = await baseQuery
            .GroupBy(o => new { o.Channel, o.Source })
            .Select(g => new { g.Key.Channel, g.Key.Source, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var channelCounts = new OrderChannelCountsDto();
        foreach (var group in channelGroups)
        {
            channelCounts.All += group.Count;
            switch (group.Channel)
            {
                case OrderChannel.Online:
                    channelCounts.Online += group.Count;
                    break;
                case OrderChannel.PhysicalPos:
                    channelCounts.PhysicalPos += group.Count;
                    break;
                case OrderChannel.Phone:
                    channelCounts.Phone += group.Count;
                    break;
                case OrderChannel.Marketplace:
                    channelCounts.Marketplace += group.Count;
                    break;
            }

            if (group.Source == OrderSource.AdminManual)
            {
                channelCounts.Panel += group.Count;
            }
        }

        var ordersQuery = baseQuery;
        var totalCount = channelCounts.All;
        if (!string.IsNullOrWhiteSpace(query.Channel))
        {
            var normalizedChannel = query.Channel.Trim().Replace("-", "_").ToLowerInvariant();
            if (normalizedChannel is "panel" or "admin" or "admin_manual" or "adminmanual")
            {
                ordersQuery = ordersQuery.Where(o => o.Source == OrderSource.AdminManual);
                totalCount = channelCounts.Panel;
            }
            else if (normalizedChannel != "all")
            {
                var channel = ParseOrderChannelFilter(query.Channel);
                ordersQuery = ordersQuery.Where(o => o.Channel == channel);
                totalCount = channel switch
                {
                    OrderChannel.Online => channelCounts.Online,
                    OrderChannel.PhysicalPos => channelCounts.PhysicalPos,
                    OrderChannel.Phone => channelCounts.Phone,
                    OrderChannel.Marketplace => channelCounts.Marketplace,
                    _ => channelCounts.All
                };
            }
        }

        if (totalCount == 0 || (long)(page - 1) * pageSize >= totalCount)
        {
            return new OrderPagedResultDto
            {
                Items = Array.Empty<OrderListItemDto>(),
                TotalCount = totalCount,
                Page = page,
                PageSize = pageSize,
                ChannelCounts = channelCounts
            };
        }

        var rows = await ordersQuery
            .OrderByDescending(o => o.CreatedTime)
            .ThenByDescending(o => o.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(o => new
            {
                o.Id,
                o.CustomerId,
                CustomerFirstName = o.Customer != null ? o.Customer.FirstName : null,
                CustomerLastName = o.Customer != null ? o.Customer.LastName : null,
                CustomerPhone = o.Customer != null ? o.Customer.PhoneNumber : null,
                o.CreatedTime,
                o.Status,
                o.Source,
                o.Channel,
                o.BranchId,
                o.RegisterId,
                o.CashierShiftId,
                o.AppliedPromotionCode,
                o.DiscountAmount,
                o.TaxRate,
                o.TaxAmount,
                o.ShippingAmount,
                Subtotal = o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPrice)) ?? 0m,
                ItemCount = o.Items.Count(),
                TotalItems = o.Items.Sum(i => (decimal?)i.Quantity) ?? 0m,
                PaymentCount = o.Payments.Count(p => !p.IsDeleted),
                PaidAmount = o.Payments
                    .Where(p => !p.IsDeleted && p.Status == PaymentStatus.Completed)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,
                HasPendingPayment = o.Payments.Any(p => !p.IsDeleted && p.Status != PaymentStatus.Completed),
                HasFailedPayment = o.Payments.Any(p => !p.IsDeleted && p.Status == PaymentStatus.Failed),
                PrimaryPaymentMethod = o.Payments
                    .Where(p => !p.IsDeleted)
                    .OrderByDescending(p => p.PaymentDate)
                    .Select(p => (PaymentMethod?)p.Method)
                    .FirstOrDefault(),
                o.PaymentDate,
                o.ShippingDate,
                o.Notes
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(row =>
        {
            var netSubtotal = Math.Max(0m, row.Subtotal - row.DiscountAmount);
            var finalTotal = Math.Max(0m, netSubtotal + row.TaxAmount + row.ShippingAmount);
            var customerName = $"{row.CustomerFirstName} {row.CustomerLastName}".Trim();

            var paymentStatus = row.PaymentCount == 0
                ? "unpaid"
                : !row.HasPendingPayment
                    ? "paid"
                    : row.PaidAmount > 0m
                        ? "partially_paid"
                        : row.HasFailedPayment
                            ? "failed"
                            : "pending";

            return new OrderListItemDto
            {
                Id = row.Id,
                UserId = row.CustomerId,
                CustomerId = row.CustomerId,
                Customer = customerName,
                CustomerPhone = row.CustomerPhone ?? string.Empty,
                OrderDate = row.CreatedTime,
                Date = row.CreatedTime.ToString("yyyy-MM-dd"),
                Status = MapClientOrderStatus(row.Status),
                Source = ToClientEnumString(row.Source.ToString()),
                Channel = MapClientOrderChannel(row.Channel),
                BranchId = row.BranchId,
                RegisterId = row.RegisterId,
                CashierShiftId = row.CashierShiftId,
                AppliedPromotionCode = row.AppliedPromotionCode,
                DiscountAmount = row.DiscountAmount,
                TaxRate = row.TaxRate,
                TaxAmount = row.TaxAmount,
                ShippingAmount = row.ShippingAmount,
                TotalAmount = finalTotal,
                TotalPrice = finalTotal,
                Total = row.Subtotal,
                FinalTotal = finalTotal,
                ItemCount = row.ItemCount,
                TotalItems = row.TotalItems,
                PaymentCount = row.PaymentCount,
                PaidAmount = row.PaidAmount,
                PaymentMethod = row.PrimaryPaymentMethod?.ToString() ?? string.Empty,
                PaymentStatus = paymentStatus,
                PaymentDate = row.PaymentDate,
                ShippingDate = row.ShippingDate,
                Notes = row.Notes ?? string.Empty
            };
        }).ToList();

        return new OrderPagedResultDto
        {
            Items = items,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
            ChannelCounts = channelCounts
        };
    }

    public async Task<OrderAnalyticsDto> GetOrderAnalyticsAsync(
        OrderAnalyticsQueryParams query,
        CancellationToken cancellationToken = default)
    {
        query ??= new OrderAnalyticsQueryParams();
        var now = DateTime.UtcNow;
        var rangeKey = string.IsNullOrWhiteSpace(query.Range) ? "monthly" : query.Range.Trim().ToLowerInvariant();
        var (start, end) = ResolveOrderAnalyticsBounds(rangeKey, query.From, query.To, now);

        var ordersQuery = _unitOfWork.Orders
            .GetAll(o => !o.IsDeleted && o.CreatedTime >= start && o.CreatedTime < end)
            .AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            var status = ParseOrderStatusFilter(query.Status);
            ordersQuery = ordersQuery.Where(o => o.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(query.Channel))
        {
            var normalizedChannel = query.Channel.Trim().Replace("-", "_").ToLowerInvariant();
            if (normalizedChannel is "panel" or "admin" or "admin_manual" or "adminmanual")
            {
                ordersQuery = ordersQuery.Where(o => o.Source == OrderSource.AdminManual);
            }
            else if (normalizedChannel != "all")
            {
                var channel = ParseOrderChannelFilter(query.Channel);
                ordersQuery = ordersQuery.Where(o => o.Channel == channel);
            }
        }

        if (!string.IsNullOrWhiteSpace(query.BranchId))
        {
            var branchId = query.BranchId.Trim();
            ordersQuery = ordersQuery.Where(o => o.BranchId == branchId);
        }

        var rows = await ordersQuery
            .Select(o => new
            {
                o.Id,
                o.CustomerId,
                o.CreatedTime,
                o.Status,
                o.Source,
                o.Channel,
                o.DiscountAmount,
                o.TaxAmount,
                o.ShippingAmount,
                Subtotal = o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPrice)) ?? 0m,
                HasCompletedPayment = o.Payments.Any(p => !p.IsDeleted && p.Status == PaymentStatus.Completed)
            })
            .ToListAsync(cancellationToken);

        var orderIds = rows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var paymentRows = orderIds.Count == 0
            ? new List<(PaymentMethod Method, decimal Amount)>()
            : (await _unitOfWork.Payments
                .GetAll(p => !p.IsDeleted && p.Status == PaymentStatus.Completed && orderIds.Contains(p.OrderId))
                .AsNoTracking()
                .GroupBy(p => p.Method)
                .Select(g => new { Method = g.Key, Amount = g.Sum(p => p.Amount) })
                .ToListAsync(cancellationToken))
                .Select(x => (x.Method, x.Amount))
                .ToList();

        decimal FinalAmountOf(decimal subtotal, decimal discount, decimal tax, decimal shipping) =>
            Math.Max(0m, Math.Max(0m, subtotal - discount) + tax + shipping);

        var reportable = rows
            .Where(r => r.Status is not (OrderStatus.Cancelled or OrderStatus.Rejected))
            .ToList();
        var returns = rows
            .Where(r => r.Status is OrderStatus.Returned or OrderStatus.PartiallyReturned)
            .ToList();
        var cancelledCount = rows.Count(r => r.Status == OrderStatus.Cancelled);
        var revenueRows = reportable
            .Where(r => r.Status is not (OrderStatus.Returned or OrderStatus.PartiallyReturned)
                        && (r.Status is OrderStatus.Completed or OrderStatus.Delivered || r.HasCompletedPayment))
            .ToList();

        var totalRevenue = revenueRows.Sum(r => FinalAmountOf(r.Subtotal, r.DiscountAmount, r.TaxAmount, r.ShippingAmount));
        var channelCounts = new OrderChannelCountsDto
        {
            All = rows.Count,
            Online = rows.Count(r => r.Channel == OrderChannel.Online),
            PhysicalPos = rows.Count(r => r.Channel == OrderChannel.PhysicalPos),
            Phone = rows.Count(r => r.Channel == OrderChannel.Phone),
            Marketplace = rows.Count(r => r.Channel == OrderChannel.Marketplace),
            Panel = rows.Count(r => r.Source == OrderSource.AdminManual)
        };

        var statusBreakdown = rows
            .GroupBy(r => MapClientOrderStatus(r.Status))
            .Select(g => new NamedValueDto(g.Key, g.Count()))
            .OrderByDescending(x => x.Value)
            .ToList();

        var channelRevenue = revenueRows
            .GroupBy(r => MapClientOrderChannel(r.Channel))
            .Select(g => new NamedValueDto(g.Key, g.Sum(x => FinalAmountOf(x.Subtotal, x.DiscountAmount, x.TaxAmount, x.ShippingAmount))))
            .OrderByDescending(x => x.Value)
            .ToList();

        var paymentMethods = paymentRows
            .Select(p => new NamedValueDto(p.Method.ToString(), p.Amount))
            .OrderByDescending(x => x.Value)
            .ToList();

        var totalDays = Math.Max(1, (int)Math.Ceiling((end - start).TotalDays));
        var useMonthlyBuckets = totalDays > 90;
        var trend = useMonthlyBuckets
            ? rows
                .GroupBy(r => new DateTime(r.CreatedTime.Year, r.CreatedTime.Month, 1, 0, 0, 0, DateTimeKind.Utc))
                .OrderBy(g => g.Key)
                .Select(g => new OrderAnalyticsTrendPointDto(
                    g.Key.ToString("yyyy-MM"),
                    g.Key,
                    g.Count(),
                    g.Where(r => r.Status is not (OrderStatus.Cancelled or OrderStatus.Rejected or OrderStatus.Returned or OrderStatus.PartiallyReturned)
                                 && (r.Status is OrderStatus.Completed or OrderStatus.Delivered || r.HasCompletedPayment))
                        .Sum(r => FinalAmountOf(r.Subtotal, r.DiscountAmount, r.TaxAmount, r.ShippingAmount)),
                    g.Count(r => r.Status is OrderStatus.Returned or OrderStatus.PartiallyReturned)))
                .ToList()
            : rows
                .GroupBy(r => r.CreatedTime.Date)
                .OrderBy(g => g.Key)
                .Select(g => new OrderAnalyticsTrendPointDto(
                    g.Key.ToString("yyyy-MM-dd"),
                    g.Key,
                    g.Count(),
                    g.Where(r => r.Status is not (OrderStatus.Cancelled or OrderStatus.Rejected or OrderStatus.Returned or OrderStatus.PartiallyReturned)
                                 && (r.Status is OrderStatus.Completed or OrderStatus.Delivered || r.HasCompletedPayment))
                        .Sum(r => FinalAmountOf(r.Subtotal, r.DiscountAmount, r.TaxAmount, r.ShippingAmount)),
                    g.Count(r => r.Status is OrderStatus.Returned or OrderStatus.PartiallyReturned)))
                .ToList();

        return new OrderAnalyticsDto
        {
            Range = rangeKey,
            StartDate = start,
            EndDate = end,
            TotalOrders = rows.Count,
            ReportableOrders = reportable.Count,
            TotalRevenue = Math.Round(totalRevenue, 2, MidpointRounding.AwayFromZero),
            TotalDiscounts = Math.Round(reportable.Sum(r => r.DiscountAmount), 2, MidpointRounding.AwayFromZero),
            TotalTax = Math.Round(reportable.Sum(r => r.TaxAmount), 2, MidpointRounding.AwayFromZero),
            TotalShipping = Math.Round(reportable.Sum(r => r.ShippingAmount), 2, MidpointRounding.AwayFromZero),
            AverageOrderValue = revenueRows.Count == 0 ? 0m : Math.Round(totalRevenue / revenueRows.Count, 2, MidpointRounding.AwayFromZero),
            UniqueCustomers = reportable.Select(r => r.CustomerId).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Count(),
            ReturnCount = returns.Count,
            ReturnRate = rows.Count == 0 ? 0m : Math.Round(returns.Count * 100m / rows.Count, 2, MidpointRounding.AwayFromZero),
            CancelledCount = cancelledCount,
            ChannelCounts = channelCounts,
            StatusBreakdown = statusBreakdown,
            ChannelRevenue = channelRevenue,
            PaymentMethods = paymentMethods,
            Trend = trend,
            UpdatedAt = now
        };
    }

    public async Task<CustomerSegmentsResponseDto> GetCustomerSegmentsAsync(
        CustomerSegmentsQueryParams query,
        CancellationToken cancellationToken = default)
    {
        query ??= new CustomerSegmentsQueryParams();
        var page = query.ResolvedPage;
        var pageSize = query.ResolvedPageSize;
        var now = DateTime.UtcNow;

        var ordersQuery = _unitOfWork.Orders
            .GetAll(o => !o.IsDeleted
                         && o.Status != OrderStatus.Cancelled
                         && o.Status != OrderStatus.Rejected)
            .AsNoTracking();

        if (query.From.HasValue)
        {
            ordersQuery = ordersQuery.Where(o => o.CreatedTime >= query.From.Value);
        }

        if (query.To.HasValue)
        {
            var to = query.To.Value;
            if (to.TimeOfDay == TimeSpan.Zero)
            {
                var toExclusive = to.Date.AddDays(1);
                ordersQuery = ordersQuery.Where(o => o.CreatedTime < toExclusive);
            }
            else
            {
                ordersQuery = ordersQuery.Where(o => o.CreatedTime <= to);
            }
        }

        var orderStats = await ordersQuery
            .GroupBy(o => o.CustomerId)
            .Select(g => new
            {
                CustomerId = g.Key,
                OrderCount = g.Count(),
                TotalSpent = g.Sum(o =>
                    (o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPrice)) ?? 0m)
                    - o.DiscountAmount + o.TaxAmount + o.ShippingAmount),
                FirstOrderDate = g.Min(o => o.CreatedTime),
                LastOrderDate = g.Max(o => o.CreatedTime)
            })
            .ToListAsync(cancellationToken);

        var statsByCustomer = orderStats
            .Where(s => !string.IsNullOrWhiteSpace(s.CustomerId))
            .ToDictionary(s => s.CustomerId, StringComparer.Ordinal);

        var allUsers = await _unitOfWork.Users
            .GetAll(u => !u.IsDeleted)
            .AsNoTracking()
            .Select(u => new
            {
                u.Id,
                u.FirstName,
                u.LastName,
                u.PhoneNumber,
                u.Email
            })
            .ToListAsync(cancellationToken);

        var userIds = allUsers.Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        var allRows = new List<CustomerSegmentRowDto>(allUsers.Count + statsByCustomer.Count);

        foreach (var u in allUsers)
        {
            statsByCustomer.TryGetValue(u.Id, out var stat);
            var orderCount = stat?.OrderCount ?? 0;
            var totalSpent = Math.Max(0m, stat?.TotalSpent ?? 0m);
            var lastOrder = stat?.LastOrderDate;
            var daysSince = lastOrder.HasValue ? Math.Max(0, (int)(now - lastOrder.Value).TotalDays) : (int?)null;

            allRows.Add(new CustomerSegmentRowDto
            {
                CustomerId = u.Id,
                Name = $"{u.FirstName} {u.LastName}".Trim(),
                PhoneNumber = u.PhoneNumber ?? string.Empty,
                Email = u.Email ?? string.Empty,
                Segment = ClassifyCustomerSegment(orderCount, totalSpent, daysSince),
                OrderCount = orderCount,
                TotalSpent = Math.Round(totalSpent, 2, MidpointRounding.AwayFromZero),
                AverageOrderValue = orderCount == 0 ? 0m : Math.Round(totalSpent / orderCount, 2, MidpointRounding.AwayFromZero),
                FirstOrderDate = stat?.FirstOrderDate,
                LastOrderDate = lastOrder,
                DaysSinceLastOrder = daysSince
            });
        }

        // Include orders referencing customer IDs not present in Users list (edge case for guest/legacy orders).
        foreach (var (customerId, stat) in statsByCustomer)
        {
            if (userIds.Contains(customerId))
                continue;

            var totalSpent = Math.Max(0m, stat.TotalSpent);
            var daysSince = Math.Max(0, (int)(now - stat.LastOrderDate).TotalDays);
            allRows.Add(new CustomerSegmentRowDto
            {
                CustomerId = customerId,
                Name = customerId,
                Segment = ClassifyCustomerSegment(stat.OrderCount, totalSpent, daysSince),
                OrderCount = stat.OrderCount,
                TotalSpent = Math.Round(totalSpent, 2, MidpointRounding.AwayFromZero),
                AverageOrderValue = stat.OrderCount == 0 ? 0m : Math.Round(totalSpent / stat.OrderCount, 2, MidpointRounding.AwayFromZero),
                FirstOrderDate = stat.FirstOrderDate,
                LastOrderDate = stat.LastOrderDate,
                DaysSinceLastOrder = daysSince
            });
        }

        var totalCustomers = allRows.Count;
        var activeCustomers = allRows.Count(r => r.OrderCount > 0);
        var totalRevenue = Math.Round(allRows.Sum(r => r.TotalSpent), 2, MidpointRounding.AwayFromZero);

        var segmentDefinitions = new (string Key, string Label)[]
        {
            ("vip", "VIP"),
            ("loyal", "Loyal"),
            ("returning", "Returning"),
            ("new", "New"),
            ("at_risk", "At Risk"),
            ("inactive", "No Orders")
        };

        var buckets = segmentDefinitions.Select(def =>
        {
            var matched = allRows.Where(r => r.Segment == def.Key).ToList();
            var segRevenue = Math.Round(matched.Sum(r => r.TotalSpent), 2, MidpointRounding.AwayFromZero);
            return new CustomerSegmentBucketDto
            {
                Key = def.Key,
                Label = def.Label,
                CustomerCount = matched.Count,
                TotalRevenue = segRevenue,
                AverageSpend = matched.Count == 0 ? 0m : Math.Round(segRevenue / matched.Count, 2, MidpointRounding.AwayFromZero),
                SharePercent = totalCustomers == 0 ? 0m : Math.Round(matched.Count * 100m / totalCustomers, 2, MidpointRounding.AwayFromZero)
            };
        }).ToList();

        IEnumerable<CustomerSegmentRowDto> filtered = allRows;
        if (!string.IsNullOrWhiteSpace(query.Segment) && !string.Equals(query.Segment.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            var seg = query.Segment.Trim().ToLowerInvariant();
            filtered = filtered.Where(r => r.Segment == seg);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            filtered = filtered.Where(r =>
                r.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.PhoneNumber.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.Email.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.CustomerId.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var filteredList = filtered
            .OrderByDescending(r => r.TotalSpent)
            .ThenByDescending(r => r.OrderCount)
            .ThenBy(r => r.Name)
            .ToList();

        return new CustomerSegmentsResponseDto
        {
            Items = filteredList.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            TotalCount = filteredList.Count,
            Page = page,
            PageSize = pageSize,
            TotalCustomers = totalCustomers,
            ActiveCustomers = activeCustomers,
            TotalRevenue = totalRevenue,
            AverageLifetimeValue = activeCustomers == 0 ? 0m : Math.Round(totalRevenue / activeCustomers, 2, MidpointRounding.AwayFromZero),
            Segments = buckets,
            UpdatedAt = now
        };
    }

    private static (DateTime Start, DateTime End) ResolveOrderAnalyticsBounds(
        string rangeKey,
        DateTime? from,
        DateTime? to,
        DateTime now)
    {
        if (from.HasValue || to.HasValue)
        {
            var start = from ?? now.Date.AddDays(-29);
            var end = to.HasValue
                ? (to.Value.TimeOfDay == TimeSpan.Zero ? to.Value.Date.AddDays(1) : to.Value)
                : now.Date.AddDays(1);
            return (start, end);
        }

        return rangeKey switch
        {
            "daily" or "today" or "1d" => (now.Date, now.Date.AddDays(1)),
            "weekly" or "7d" => (now.Date.AddDays(-6), now.Date.AddDays(1)),
            "30d" => (now.Date.AddDays(-29), now.Date.AddDays(1)),
            "90d" or "quarterly" => (now.Date.AddDays(-89), now.Date.AddDays(1)),
            "yearly" or "365d" or "1y" => (new DateTime(now.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(now.Year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            _ => (new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1))
        };
    }

    private static string ClassifyCustomerSegment(int orderCount, decimal totalSpent, int? daysSinceLastOrder)
    {
        if (orderCount <= 0)
            return "inactive";

        if (daysSinceLastOrder is > 90)
            return "at_risk";

        if (orderCount >= 6 || totalSpent >= 10_000_000m)
            return "vip";

        if (orderCount >= 4)
            return "loyal";

        if (orderCount >= 2)
            return "returning";

        return "new";
    }

    public async Task<IEnumerable<OrderDto>> ListReturnsAsync() => _mapper.Map<IEnumerable<OrderDto>>(await _unitOfWork.Orders.GetAllAsync(q => q.Where(o => !o.IsDeleted && (o.Status == OrderStatus.Returned || o.Status == OrderStatus.PartiallyReturned)).OrderByDescending(o => o.CreatedTime).Include(o => o.Customer).Include(o => o.Items).ThenInclude(i => i.Product).Include(o => o.Payments)));

    public async Task UpdateOrderStatusAsync(string orderId, OrderStatus status)
    {
        var order = await LoadOrderForUpdateAsync(orderId);
        ApplyOrderStatus(order, status);
        await _unitOfWork.SaveChangesAsync();
        await _cacheService.SetCachedDataAsync(order.Id, _mapper.Map<OrderDto>(order), TimeSpan.FromHours(3));
    }

    public async Task<OrderDto> UpdateManualOrderAsync(string orderId, UpdateManualOrderRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request), "Order update payload is required.");

        var order = await LoadOrderForUpdateAsync(orderId);
        var modified = false;

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            ApplyOrderStatus(order, ParseClientOrderStatus(request.Status));
            modified = true;
        }

        if (request.Notes is not null)
        {
            order.Notes = request.Notes.Trim();
            modified = true;
        }

        var hasCoordinatesInput = HasCoordinatesInput(
            (request.CustomerLatitude, request.CustomerLongitude),
            (request.ShippingLatitude, request.ShippingLongitude),
            (request.Coordinates?.Latitude, request.Coordinates?.Longitude),
            (request.ShippingAddress?.Latitude, request.ShippingAddress?.Longitude),
            (request.ShippingAddress?.Coordinates?.Latitude, request.ShippingAddress?.Coordinates?.Longitude));

        var resolvedCoordinates = hasCoordinatesInput
            ? ResolveCoordinates(
                (request.CustomerLatitude, request.CustomerLongitude),
                (request.ShippingLatitude, request.ShippingLongitude),
                (request.Coordinates?.Latitude, request.Coordinates?.Longitude),
                (request.ShippingAddress?.Latitude, request.ShippingAddress?.Longitude),
                (request.ShippingAddress?.Coordinates?.Latitude, request.ShippingAddress?.Coordinates?.Longitude))
            : null;

        if (request.ShippingAddress is not null || request.CustomerAddress is not null || hasCoordinatesInput)
        {
            var existingAddress = order.ShippingAddress ?? new ShippingAddress();
            var finalCoordinates = hasCoordinatesInput
                ? resolvedCoordinates
                : LocationCoordinates.TryCreate(
                    order.ShippingLatitude ?? existingAddress.Latitude,
                    order.ShippingLongitude ?? existingAddress.Longitude);

            var updatedAddress = CreateShippingAddress(
                request.ShippingAddress,
                fallbackAddressLine1: request.CustomerAddress ?? existingAddress.AddressLine1,
                fallbackStreet: existingAddress.Street,
                fallbackCity: existingAddress.City,
                fallbackState: existingAddress.State,
                fallbackPostalCode: existingAddress.PostalCode,
                fallbackCountry: existingAddress.Country,
                coordinates: finalCoordinates);

            order.ShippingAddress ??= new ShippingAddress();
            order.ShippingAddress.AddressLine1 = updatedAddress.AddressLine1;
            order.ShippingAddress.Street = updatedAddress.Street;
            order.ShippingAddress.City = updatedAddress.City;
            order.ShippingAddress.State = updatedAddress.State;
            order.ShippingAddress.PostalCode = updatedAddress.PostalCode;
            order.ShippingAddress.Country = updatedAddress.Country;
            order.ShippingAddress.Latitude = updatedAddress.Latitude;
            order.ShippingAddress.Longitude = updatedAddress.Longitude;

            order.ShippingLatitude = finalCoordinates?.Latitude;
            order.ShippingLongitude = finalCoordinates?.Longitude;
            modified = true;
        }

        if (modified)
        {
            order.ModifiedTime = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();
        }

        var orderDto = _mapper.Map<OrderDto>(order);
        if (modified)
        {
            await _cacheService.SetCachedDataAsync(order.Id, orderDto, TimeSpan.FromHours(3));
        }

        return orderDto;
    }

    public async Task CancelOrderAsync(string orderId)
    {
        await _financeService.EnsureDefaultsAsync();

        await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var order = await LoadOrderForUpdateAsync(orderId);
            if (order.Status is OrderStatus.Shipped or OrderStatus.Delivered or OrderStatus.Returned or OrderStatus.PartiallyReturned)
            {
                throw new InvalidOperationException($"Cannot cancel an order in '{order.Status}' status.");
            }
            if (order.Status == OrderStatus.Cancelled)
            {
                throw new InvalidOperationException("Order is already cancelled.");
            }

            order.Status = OrderStatus.Cancelled;
            order.ModifiedTime = DateTime.UtcNow;

            var restoredCogs = await RestoreInventoryForOrderAsync(order.Items);
            await _unitOfWork.Promotions.ReleaseOrderPromotionsAsync(order.Id, ct);
            await _unitOfWork.SaveChangesAsync();

            if (restoredCogs > 0m)
            {
                await _financeService.RecordInventoryCogsReversalAsync(new RecordInventoryCogsDto
                {
                    OrderId = order.Id,
                    Amount = restoredCogs,
                    Currency = FinanceMoney.CanonicalCurrency,
                    BranchId = ResolveOrderBranchId(order),
                    Description = $"Inventory/COGS reversal for cancelled order {order.Id}",
                    AccountingDate = DateTime.UtcNow
                }, ct);
            }

            return true;
        });

        await _cacheService.RemoveCachedDataAsync(orderId);
    }

    public async Task<int> ReleaseExpiredReservationsAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        // First-pass indexed projection: seek Orders(Status, IsDeleted) and probe Payments(OrderId, Status, ExpiresAt)
        // selecting ONLY Order.Id strings (no ShippingAddress owned-type join or full entity load).
        var candidateOrderIds = await _unitOfWork.Orders
            .GetAll()
            .Where(o => o.Status == OrderStatus.PendingPayment
                        && !o.IsDeleted
                        && o.Payments.Any(p => !p.IsDeleted
                                               && p.Status != PaymentStatus.Completed
                                               && p.ExpiresAt != null
                                               && p.ExpiresAt <= now))
            .Select(o => o.Id)
            .ToListAsync(cancellationToken);

        if (candidateOrderIds.Count == 0)
        {
            return 0;
        }

        // Exclude any candidate order that also has a completed payment or an active unexpired payment.
        var nonExpiredOrderIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chunk in candidateOrderIds.Chunk(500))
        {
            var chunkIds = chunk;
            var activeOrPaidIds = await _unitOfWork.Payments
                .GetAll()
                .Where(p => !p.IsDeleted
                            && chunkIds.Contains(p.OrderId)
                            && (p.Status == PaymentStatus.Completed
                                || (p.ExpiresAt != null && p.ExpiresAt > now)))
                .Select(p => p.OrderId)
                .Distinct()
                .ToListAsync(cancellationToken);

            foreach (var id in activeOrPaidIds)
            {
                nonExpiredOrderIds.Add(id);
            }
        }

        var expiredOrderIds = candidateOrderIds
            .Where(id => !nonExpiredOrderIds.Contains(id))
            .ToList();

        if (expiredOrderIds.Count == 0)
        {
            return 0;
        }

        await _financeService.EnsureDefaultsAsync(cancellationToken);

        var releasedCount = 0;
        foreach (var orderId in expiredOrderIds)
        {
            var wasReleased = await _unitOfWork.ExecuteInTransactionAsync(async ct =>
            {
                var order = await LoadOrderForUpdateAsync(orderId);
                if (order.Status != OrderStatus.PendingPayment)
                {
                    return false;
                }

                if (order.Payments.Any(p => !p.IsDeleted && p.Status == PaymentStatus.Completed))
                {
                    return false;
                }

                var latestExpiry = order.Payments
                    .Where(p => !p.IsDeleted && p.ExpiresAt.HasValue)
                    .Select(p => p.ExpiresAt!.Value)
                    .DefaultIfEmpty(DateTime.MaxValue)
                    .Max();

                if (latestExpiry > DateTime.UtcNow)
                {
                    return false;
                }

                var releaseTime = DateTime.UtcNow;
                order.Status = OrderStatus.Cancelled;
                order.ModifiedTime = releaseTime;

                foreach (var pendingPayment in order.Payments.Where(p => !p.IsDeleted && p.Status == PaymentStatus.Pending))
                {
                    pendingPayment.Status = PaymentStatus.Failed;
                    pendingPayment.ModifiedTime = releaseTime;
                }

                var restoredCogs = await RestoreInventoryForOrderAsync(order.Items);
                await _unitOfWork.Promotions.ReleaseOrderPromotionsAsync(order.Id, ct);
                await _unitOfWork.SaveChangesAsync();

                if (restoredCogs > 0m)
                {
                    await _financeService.RecordInventoryCogsReversalAsync(new RecordInventoryCogsDto
                    {
                        OrderId = order.Id,
                        Amount = restoredCogs,
                        Currency = FinanceMoney.CanonicalCurrency,
                        BranchId = ResolveOrderBranchId(order),
                        Description = $"Inventory/COGS reversal for expired order {order.Id}",
                        AccountingDate = releaseTime
                    }, ct);
                }

                return true;
            }, cancellationToken);

            if (wasReleased)
            {
                releasedCount++;
                await _cacheService.RemoveCachedDataAsync(orderId);
            }
        }

        return releasedCount;
    }

    public async Task CreateReturnAsync(CreateReturnRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.OrderId)) throw new ArgumentException("Order ID is required.");
        if (request.TotalRefund < 0m) throw new ArgumentException("Total refund cannot be negative.");

        await _financeService.EnsureDefaultsAsync();

        await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var order = await LoadOrderForUpdateAsync(request.OrderId);
            if (order.Status == OrderStatus.Cancelled)
            {
                throw new InvalidOperationException("Cannot return a cancelled order.");
            }
            if (order.Status == OrderStatus.Returned)
            {
                throw new InvalidOperationException("Order has already been fully returned.");
            }

            var itemsToRestore = ResolveReturnItemsToRestore(order, request);
            order.Status = request.TotalRefund >= order.FinalAmount ? OrderStatus.Returned : OrderStatus.PartiallyReturned;
            order.ModifiedTime = DateTime.UtcNow;

            var restoredCogs = await RestoreInventoryForOrderAsync(itemsToRestore);
            if (order.Status == OrderStatus.Returned)
            {
                await _unitOfWork.Promotions.ReleaseOrderPromotionsAsync(order.Id, ct);
            }
            await _unitOfWork.SaveChangesAsync();

            await SyncRefundsToFinanceAsync(order, request, ct);

            if (restoredCogs > 0m)
            {
                await _financeService.RecordInventoryCogsReversalAsync(new RecordInventoryCogsDto
                {
                    OrderId = order.Id,
                    Amount = restoredCogs,
                    Currency = FinanceMoney.CanonicalCurrency,
                    BranchId = ResolveOrderBranchId(order),
                    Description = $"Inventory/COGS reversal for returned order {order.Id}",
                    AccountingDate = DateTime.UtcNow
                }, ct);
            }

            return true;
        });

        await _cacheService.RemoveCachedDataAsync(request.OrderId);
    }

    private async Task<Order> LoadOrderAsync(string orderId) => await _unitOfWork.Orders.GetByIdAsync(orderId, q => q.Include(o => o.Customer).Include(o => o.Items).ThenInclude(i => i.Product).Include(o => o.Payments)) ?? throw new KeyNotFoundException($"Order with ID {orderId} not found.");

    private async Task<Order> LoadOrderForUpdateAsync(string orderId)
    {
        var orders = await _unitOfWork.Orders.GetAllAsync(q => q
            .AsTracking()
            .Where(o => o.Id == orderId)
            .Include(o => o.Customer)
            .Include(o => o.Items)
            .ThenInclude(i => i.Product)
            .Include(o => o.Payments));

        return orders.FirstOrDefault() ?? throw new KeyNotFoundException($"Order with ID {orderId} not found.");
    }

    private static void ApplyOrderStatus(Order order, OrderStatus status)
    {
        order.Status = status;
        if (status == OrderStatus.Shipped) order.ShippingDate = DateTime.UtcNow;
        if (status is OrderStatus.Delivered or OrderStatus.Completed) order.PaymentDate ??= DateTime.UtcNow;
    }

    private static OrderStatus ParseClientOrderStatus(string status) => status.Trim().Replace("-", "_").ToLowerInvariant() switch
    {
        "pending" => OrderStatus.Pending,
        "pending_payment" or "pendingpayment" => OrderStatus.PendingPayment,
        "approved" => OrderStatus.Processing,
        "processing" => OrderStatus.Processing,
        "rejected" => OrderStatus.Rejected,
        "shipped" => OrderStatus.Shipped,
        "delivered" => OrderStatus.Delivered,
        "completed" => OrderStatus.Completed,
        "cancelled" or "canceled" => OrderStatus.Cancelled,
        "returned" => OrderStatus.Returned,
        "partially_returned" or "partiallyreturned" => OrderStatus.PartiallyReturned,
        _ => throw new ArgumentException($"Unsupported order status '{status}'.")
    };

    private static OrderStatus ParseOrderStatusFilter(string status)
    {
        if (Enum.TryParse<OrderStatus>(status.Trim(), ignoreCase: true, out var parsed) &&
            Enum.IsDefined(typeof(OrderStatus), parsed))
        {
            return parsed;
        }

        return ParseClientOrderStatus(status);
    }

    private static OrderChannel ParseOrderChannelFilter(string channel)
    {
        var normalized = channel.Trim().Replace("-", "_").ToLowerInvariant();
        return normalized switch
        {
            "online" or "storefront" => OrderChannel.Online,
            "physical_pos" or "physicalpos" or "pos" or "in_store" or "instore" => OrderChannel.PhysicalPos,
            "phone" or "call" or "telephone" => OrderChannel.Phone,
            "marketplace" or "market" => OrderChannel.Marketplace,
            _ => throw new ArgumentException($"Unsupported order channel '{channel}'.")
        };
    }

    private static string MapClientOrderStatus(OrderStatus status) => status switch
    {
        OrderStatus.Processing => "approved",
        OrderStatus.Pending => "pending",
        OrderStatus.Rejected => "rejected",
        OrderStatus.Shipped => "shipped",
        OrderStatus.Delivered or OrderStatus.Completed => "delivered",
        _ => ToClientEnumString(status.ToString())
    };

    private static string MapClientOrderChannel(OrderChannel channel) => channel switch
    {
        OrderChannel.Online => "online",
        OrderChannel.PhysicalPos => "physical_pos",
        OrderChannel.Phone => "phone",
        OrderChannel.Marketplace => "marketplace",
        _ => "online"
    };

    private static string ToClientEnumString(string value) =>
        string.Concat(value.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    private static OrderSource ResolveOrderSource(string? channel) => (channel ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "online" or "storefront" => OrderSource.Storefront,
        _ => OrderSource.AdminManual
    };

    private static bool HasCoordinatesInput(params (double? Lat, double? Lng)[] candidates)
    {
        return candidates.Any(c => c.Lat.HasValue || c.Lng.HasValue);
    }

    private static LocationCoordinates? ResolveCoordinates(params (double? Lat, double? Lng)[] candidates)
    {
        foreach (var (lat, lng) in candidates)
        {
            if (lat.HasValue || lng.HasValue)
            {
                return LocationCoordinates.TryCreate(lat, lng);
            }
        }

        return null;
    }

    private ShippingAddress CreateShippingAddress(
        ShippingAddressDto? shippingAddress,
        string? fallbackAddressLine1 = null,
        string? fallbackStreet = null,
        string? fallbackCity = null,
        string? fallbackState = null,
        string? fallbackPostalCode = null,
        string? fallbackCountry = null,
        LocationCoordinates? coordinates = null)
    {
        var address = shippingAddress is not null ? _mapper.Map<ShippingAddress>(shippingAddress) : new ShippingAddress();
        address.AddressLine1 = NormalizeAddressPart(address.AddressLine1, fallbackAddressLine1);
        address.Street = NormalizeAddressPart(address.Street, fallbackStreet);
        address.City = NormalizeAddressPart(address.City, fallbackCity);
        address.State = NormalizeAddressPart(address.State, fallbackState);
        address.PostalCode = NormalizeAddressPart(address.PostalCode, fallbackPostalCode);
        address.Country = NormalizeAddressPart(address.Country, fallbackCountry);
        address.Latitude = coordinates?.Latitude;
        address.Longitude = coordinates?.Longitude;
        return address;
    }

    private static string NormalizeAddressPart(string? value, string? fallback = null)
    {
        if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
        return string.IsNullOrWhiteSpace(fallback) ? string.Empty : fallback.Trim();
    }

    private static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static void ValidateManualOrderRequest(CreateManualOrderRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request), "Order request body is required.");
        if (request.Items is null || request.Items.Count == 0) throw new InvalidOperationException("Cannot create an order without items.");
        if (request.Payments is null) throw new InvalidOperationException("Payments must be provided. Send an empty list when no payment was made yet.");

        var invalidItemIndex = request.Items.FindIndex(i => i.ProductId <= 0 || i.Quantity <= 0 || i.UnitPrice < 0 || i.TotalPrice < 0);
        if (invalidItemIndex >= 0)
            throw new InvalidOperationException($"Order item #{invalidItemIndex + 1} is invalid. ProductId must be positive, Quantity must be greater than zero, and prices cannot be negative.");

        if (request.DiscountAmount < 0) throw new InvalidOperationException("Discount amount cannot be negative.");
        if (request.FinalTotal < 0) throw new InvalidOperationException("Final total cannot be negative.");

        var invalidPaymentIndex = request.Payments.FindIndex(p => p.Amount < 0);
        if (invalidPaymentIndex >= 0) throw new InvalidOperationException($"Payment #{invalidPaymentIndex + 1} is invalid. Payment amount cannot be negative.");
    }

    private static void ValidateStorefrontOrderRequest(CreateStorefrontOrderRequest request)
    {
        if (request is null) throw new ArgumentNullException(nameof(request), "Order request body is required.");
        if (string.IsNullOrWhiteSpace(request.UserId)) throw new InvalidOperationException("A user ID is required to create an order.");
        if (request.Items is null || request.Items.Count == 0) throw new InvalidOperationException("Cannot create an order without items.");

        var invalidItemIndex = request.Items.FindIndex(item => item.ProductId <= 0 || item.Quantity <= 0 || item.Price < 0);
        if (invalidItemIndex >= 0)
            throw new InvalidOperationException($"Order item #{invalidItemIndex + 1} is invalid. ProductId and Quantity must be positive and Price cannot be negative.");
    }

    private async Task<string> ResolveCustomerAsync(CreateManualOrderRequest request, LocationCoordinates? coordinates)
    {
        if (!string.IsNullOrWhiteSpace(request.CustomerId)) return request.CustomerId;
        var existing = !string.IsNullOrWhiteSpace(request.CustomerPhone) ? await _unitOfWork.Users.GetSingleAsync(u => u.PhoneNumber == request.CustomerPhone) : null;
        if (existing is not null) return existing.Id;
        var user = new User { Id = Guid.NewGuid().ToString(), Username = request.CustomerPhone ?? request.CustomerEmail ?? Guid.NewGuid().ToString("N"), Email = request.CustomerEmail ?? string.Empty, PhoneNumber = request.CustomerPhone ?? string.Empty, FirstName = request.Customer, LastName = string.Empty, PasswordHash = string.Empty, IsActive = true, CreatedTime = DateTime.UtcNow };
        await _unitOfWork.Users.AddAsync(user);
        var role = await _unitOfWork.Roles.GetSingleAsync(r => r.Name == "Customer");
        if (role is not null) await _unitOfWork.UserRoles.AddAsync(new UserRole { UserId = user.Id, RoleId = role.Id });

        if (!string.IsNullOrWhiteSpace(request.CustomerAddress) || coordinates is not null)
        {
            await _unitOfWork.UserAddresses.AddAsync(new UserAddress
            {
                UserId = user.Id,
                FullName = request.Customer?.Trim(),
                Street = NormalizeAddressPart(request.ShippingAddress?.Street, request.CustomerAddress),
                City = NormalizeAddressPart(request.ShippingAddress?.City),
                State = NormalizeAddressPart(request.ShippingAddress?.State),
                ZipCode = NormalizeAddressPart(request.ShippingAddress?.PostalCode),
                Country = NormalizeAddressPart(request.ShippingAddress?.Country, "Iran"),
                Latitude = coordinates?.Latitude,
                Longitude = coordinates?.Longitude,
                IsPrimary = true
            });
        }

        return user.Id;
    }

    private async Task SyncPaymentsToFinanceAsync(Order order, ResolvedOrderContext resolved, CancellationToken cancellationToken)
    {
        var paymentDtos = order.Payments
            .Where(p => p.Method != PaymentMethod.Credit && p.Status == PaymentStatus.Completed && p.Amount > 0m)
            .Select(payment => new RecordOrderFinanceDto
            {
                OrderId = order.Id,
                Amount = payment.Amount,
                Currency = FinanceMoney.CanonicalCurrency,
                PaymentId = payment.Id,
                IdempotencyKey = $"order-payment:{order.Id}:{payment.Id}",
                FinanceAccountId = ResolvePaymentAccountId(payment.FinanceAccountId, resolved.DefaultFinanceAccountId),
                BranchId = string.IsNullOrWhiteSpace(payment.BranchId) ? order.BranchId : payment.BranchId,
                PaymentMethod = MapFinanceMethod(payment.Method),
                CounterpartyId = order.CustomerId,
                CounterpartyName = order.Customer?.FirstName
            })
            .ToList();

        if (paymentDtos.Count > 0)
        {
            await _financeService.RecordOrderPaymentsAsync(paymentDtos, cancellationToken);
        }

        var creditDtos = order.Payments
            .Where(p => p.Method == PaymentMethod.Credit && p.Status != PaymentStatus.Failed && p.Amount > 0m)
            .Select(payment => new RecordCustomerCreditDto
            {
                OrderId = order.Id,
                CustomerId = order.CustomerId,
                BranchId = string.IsNullOrWhiteSpace(payment.BranchId) ? order.BranchId : payment.BranchId,
                PaymentId = payment.Id,
                Amount = payment.Amount,
                Currency = FinanceMoney.CanonicalCurrency,
                DueDate = payment.DueDate,
                AccountingDate = order.CreatedTime,
                Notes = $"Customer credit (AR) for order {order.Id}"
            })
            .ToList();

        if (creditDtos.Count > 0)
        {
            await _financeService.RecordCustomerCreditsAsync(creditDtos, cancellationToken);
        }
    }

    private async Task ComputeOrderTaxAndShippingAsync(
        Order order,
        decimal requestedTaxRate,
        decimal requestedShippingAmount,
        CancellationToken cancellationToken,
        string? shippingMethod = null,
        bool enforceFreeThresholdWithoutMethod = false)
    {
        if (requestedTaxRate < 0m) throw new ArgumentException("Tax rate cannot be negative.");
        if (requestedShippingAmount < 0m) throw new ArgumentException("Shipping amount cannot be negative.");

        var effectiveRate = requestedTaxRate > 1m ? requestedTaxRate / 100m : requestedTaxRate;
        var shippingAmount = ShippingCalculator.CalculateShippingAmount(
            shippingMethod,
            order.NetSubtotal,
            requestedShippingAmount,
            enforceFreeThresholdWithoutMethod);

        order.TaxRate = effectiveRate;
        order.ShippingAmount = shippingAmount;

        if (effectiveRate <= 0m)
        {
            order.TaxAmount = 0m;
            return;
        }

        var productIds = order.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await _unitOfWork.Products.GetAllAsync(q => q
            .Where(p => productIds.Contains(p.Id))
            .Include(p => p.Category));
        var productMap = products.ToDictionary(p => p.Id);

        decimal grossSubtotal = 0m;
        decimal taxableGross = 0m;
        foreach (var item in order.Items)
        {
            var lineTotal = item.Quantity * item.UnitPrice;
            grossSubtotal += lineTotal;
            var isExempt = productMap.TryGetValue(item.ProductId, out var product)
                           && (product.IsTaxExempt || (product.Category?.IsTaxExempt ?? false));
            if (!isExempt)
            {
                taxableGross += lineTotal;
            }
        }

        var taxableRatio = grossSubtotal > 0m ? taxableGross / grossSubtotal : 0m;
        var taxableNetSubtotal = Math.Max(0m, taxableGross - (order.DiscountAmount * taxableRatio));
        order.TaxAmount = FinanceMoney.Normalize(taxableNetSubtotal * effectiveRate, FinanceMoney.CanonicalCurrency);
    }

    private async Task SyncRefundsToFinanceAsync(Order order, CreateReturnRequest request, CancellationToken cancellationToken)
    {
        var refunds = request.Refunds ?? new List<OrderPaymentSplitDto>();
        if (refunds.Count == 0) return;

        var needsFallback = refunds.Any(r => !IsCredit(r.Method) && r.Amount > 0m && (string.IsNullOrWhiteSpace(r.FinanceAccountId) || string.IsNullOrWhiteSpace(r.BranchId)));
        OnlineStoreFinanceDefaultsDto? onlineDefaults = needsFallback
            ? await _financeService.ResolveOnlineStoreDefaultsAsync(cancellationToken: cancellationToken)
            : null;
        var fallbackBranchId = order.BranchId ?? onlineDefaults?.BranchId;
        var fallbackAccountId = order.Payments?.Select(p => p.FinanceAccountId).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))
            ?? onlineDefaults?.FinanceAccountId;

        var dtos = refunds
            .Where(s => !IsCredit(s.Method) && s.Amount > 0m)
            .Select(refund =>
            {
                var refundKey = !string.IsNullOrWhiteSpace(refund.Id)
                    ? refund.Id.Trim()
                    : !string.IsNullOrWhiteSpace(refund.GatewayTxnId)
                        ? refund.GatewayTxnId.Trim()
                        : Guid.NewGuid().ToString();

                return new RecordOrderRefundDto
                {
                    OrderId = order.Id,
                    Amount = refund.Amount,
                    Currency = FinanceMoney.CanonicalCurrency,
                    PaymentId = refundKey,
                    IdempotencyKey = $"order-refund:{order.Id}:{refundKey}",
                    FinanceAccountId = ResolvePaymentAccountId(refund.FinanceAccountId, fallbackAccountId),
                    BranchId = string.IsNullOrWhiteSpace(refund.BranchId) ? fallbackBranchId : refund.BranchId.Trim(),
                    PaymentMethod = MapFinanceMethod(refund.Method),
                    CounterpartyId = order.CustomerId,
                    CounterpartyName = order.Customer?.FirstName,
                    Description = string.IsNullOrWhiteSpace(request.Notes)
                        ? $"Customer refund for order {order.Id}"
                        : request.Notes.Trim()
                };
            })
            .ToList();

        if (dtos.Count > 0)
        {
            await _financeService.RecordOrderRefundsAsync(dtos, cancellationToken);
        }
    }

    private sealed record ResolvedOrderContext(
        OrderChannel Channel,
        string? BranchId,
        string? RegisterId,
        string? CashierShiftId,
        string? DefaultFinanceAccountId);

    private static OrderChannel ResolveOrderChannel(string? channel, string? registerId)
    {
        var normalized = (channel ?? string.Empty).Trim().Replace("-", "_").ToLowerInvariant();
        return normalized switch
        {
            "online" or "storefront" => OrderChannel.Online,
            "physical_pos" or "physicalpos" or "pos" or "in_store" or "instore" => OrderChannel.PhysicalPos,
            "phone" or "call" or "telephone" => OrderChannel.Phone,
            "marketplace" or "market" => OrderChannel.Marketplace,
            _ => !string.IsNullOrWhiteSpace(registerId) ? OrderChannel.PhysicalPos : OrderChannel.Online
        };
    }

    private async Task<ResolvedOrderContext> ResolveOrderContextAsync(
        OrderChannel channel,
        string? requestedBranchId,
        string? registerId,
        string? cashierShiftId,
        CancellationToken cancellationToken)
    {
        if (channel == OrderChannel.PhysicalPos)
        {
            if (string.IsNullOrWhiteSpace(requestedBranchId))
            {
                throw new InvalidOperationException("Physical POS orders require an active BranchId.");
            }
            if (string.IsNullOrWhiteSpace(registerId))
            {
                throw new InvalidOperationException("Physical POS orders require an active RegisterId.");
            }

            var branchId = requestedBranchId.Trim();
            var regId = registerId.Trim();

            var branch = await _unitOfWork.Finance.FinanceBranches
                .FirstOrDefaultAsync(b => b.Id == branchId && !b.IsDeleted, cancellationToken)
                ?? throw new KeyNotFoundException($"Branch '{branchId}' was not found.");
            if (!branch.IsActive)
            {
                throw new InvalidOperationException($"Branch '{branch.Name}' is inactive and cannot accept POS orders.");
            }

            var register = await _unitOfWork.Finance.CashRegisters
                .FirstOrDefaultAsync(r => r.Id == regId && !r.IsDeleted, cancellationToken)
                ?? throw new KeyNotFoundException($"Cash register '{regId}' was not found.");
            if (!register.IsActive)
            {
                throw new InvalidOperationException($"Cash register '{register.Name}' is inactive.");
            }
            if (!string.Equals(register.BranchId, branch.Id, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Cash register '{register.Name}' does not belong to branch '{branch.Name}'.");
            }

            string? resolvedShiftId = null;
            if (!string.IsNullOrWhiteSpace(cashierShiftId))
            {
                var shiftId = cashierShiftId.Trim();
                var shift = await _unitOfWork.Finance.CashierShifts
                    .FirstOrDefaultAsync(s => s.Id == shiftId && !s.IsDeleted, cancellationToken)
                    ?? throw new KeyNotFoundException($"Cashier shift '{shiftId}' was not found.");
                if (!string.Equals(shift.RegisterId, register.Id, StringComparison.Ordinal)
                    || !string.Equals(shift.BranchId, branch.Id, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Cashier shift '{shiftId}' does not match register '{register.Name}' and branch '{branch.Name}'.");
                }
                if (shift.Status != CashierShiftStatus.Open)
                {
                    throw new InvalidOperationException($"Cashier shift '{shiftId}' is {shift.Status} and cannot accept new POS orders.");
                }
                resolvedShiftId = shift.Id;
            }
            else
            {
                resolvedShiftId = await _unitOfWork.Finance.CashierShifts
                    .Where(s => s.RegisterId == register.Id && s.Status == CashierShiftStatus.Open && !s.IsDeleted)
                    .Select(s => s.Id)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            return new ResolvedOrderContext(channel, branch.Id, register.Id, resolvedShiftId, register.FinanceAccountId);
        }

        if (!string.IsNullOrWhiteSpace(requestedBranchId))
        {
            var branchId = requestedBranchId.Trim();
            var branch = await _unitOfWork.Finance.FinanceBranches
                .FirstOrDefaultAsync(b => b.Id == branchId && !b.IsDeleted, cancellationToken)
                ?? throw new KeyNotFoundException($"Branch '{branchId}' was not found.");
            if (!branch.IsActive)
            {
                throw new InvalidOperationException($"Branch '{branch.Name}' is inactive.");
            }

            var accountId = await _unitOfWork.Finance.FinanceAccounts
                .Where(a => a.BranchId == branch.Id && a.Type == FinanceAccountType.PaymentGateway && a.IsActive && !a.IsDeleted)
                .Select(a => a.Id)
                .FirstOrDefaultAsync(cancellationToken)
                ?? await _unitOfWork.Finance.FinanceAccounts
                    .Where(a => a.BranchId == branch.Id && a.IsActive && !a.IsDeleted)
                    .Select(a => a.Id)
                    .FirstOrDefaultAsync(cancellationToken);

            return new ResolvedOrderContext(channel, branch.Id, null, null, accountId);
        }

        var onlineDefaults = await _financeService.ResolveOnlineStoreDefaultsAsync(cancellationToken: cancellationToken);
        return new ResolvedOrderContext(
            channel,
            onlineDefaults?.BranchId,
            null,
            null,
            onlineDefaults?.FinanceAccountId);
    }

    private async Task<Dictionary<long, (Product Product, decimal UnitPrice)>> LoadCatalogPricesAsync(
        IEnumerable<long> productIds,
        CancellationToken cancellationToken)
    {
        var ids = productIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<long, (Product, decimal)>();
        }

        var products = await _unitOfWork.Products.GetAllAsync(q => q
            .AsNoTracking()
            .Where(p => ids.Contains(p.Id) && !p.IsDeleted)
            .Include(p => p.Batches));

        Dictionary<long, decimal>? fallbackUnitPrices = null;
        var map = new Dictionary<long, (Product, decimal)>(products.Count());

        foreach (var product in products)
        {
            var price = ProductPricingCalculator.ResolveDisplayPrice(product);
            if (price <= 0m)
            {
                if (fallbackUnitPrices == null)
                {
                    var prices = await _unitOfWork.ProductUnitPrices.GetAllAsync(q => q
                        .AsNoTracking()
                        .Where(u => ids.Contains(u.ProductId) && !u.IsDeleted && u.Price > 0m));
                    fallbackUnitPrices = prices
                        .GroupBy(u => u.ProductId)
                        .ToDictionary(
                            g => g.Key,
                            g => g.OrderByDescending(u => u.CreatedTime).ThenByDescending(u => u.Id).First().Price);
                }

                fallbackUnitPrices.TryGetValue(product.Id, out price);
            }

            var normalized = price > 0m ? FinanceMoney.Normalize(price, FinanceMoney.CanonicalCurrency) : 0m;
            map[product.Id] = (product, normalized);
        }

        return map;
    }

    private async Task<bool> HasOverridePricePermissionAsync(CancellationToken cancellationToken)
    {
        var userId = _currentUserService?.UserId;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return false;
        }

        var users = await _unitOfWork.Users.GetAllAsync(q => q
            .AsNoTracking()
            .Where(u => u.Id == userId.Trim() && !u.IsDeleted)
            .Include(u => u.UserPermissions)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                    .ThenInclude(r => r.RolePermissions));

        var user = users.FirstOrDefault();
        IEnumerable<string> permissions = user != null
            ? PermissionCatalog.ResolveEffectivePermissions(user)
            : (_currentUserService?.Claims ?? Enumerable.Empty<System.Security.Claims.Claim>())
                .Where(c => string.Equals(c.Type, "permission", StringComparison.Ordinal))
                .Select(c => c.Value);

        return PermissionCatalog.HasPermission(permissions, PermissionCatalog.OrdersOverridePrice)
               || PermissionCatalog.HasPermission(permissions, "Orders.OverridePrice");
    }

    private FinancialAuditLog BuildPriceOverrideAuditLog(
        string orderId,
        long productId,
        decimal quantity,
        decimal catalogPrice,
        decimal overridePrice)
    {
        var actor = _currentUserService?.UserId ?? "unknown";
        var now = DateTime.UtcNow;
        return new FinancialAuditLog
        {
            Id = Guid.NewGuid().ToString(),
            TenantId = FinanceDefaults.TenantId,
            EntityName = "OrderPriceOverride",
            EntityId = orderId,
            Action = "OverridePrice",
            BeforeJson = JsonSerializer.Serialize(new { productId, catalogUnitPrice = catalogPrice, quantity }),
            AfterJson = JsonSerializer.Serialize(new { productId, overrideUnitPrice = overridePrice, quantity }),
            CreatedBy = actor,
            CreatedTime = now,
            ModifiedBy = actor,
            ModifiedTime = now
        };
    }

    private async Task ApplyPromotionCodeAsync(Order order, string promotionCode, CancellationToken cancellationToken)
    {
        var promoService = _promotionService ?? new PromotionService(_unitOfWork, _mapper, _cacheService);
        var reservation = await promoService.ValidateAndReserveDiscountAsync(new ReserveDiscountRequestDto
        {
            OrderId = order.Id,
            Code = promotionCode,
            UserId = order.CustomerId,
            Channel = order.Channel,
            BranchId = order.BranchId,
            IncludeSubcategories = true,
            Items = order.Items.Select(i => new DiscountCalculationItemDto
            {
                ProductId = i.ProductId,
                Quantity = i.Quantity,
                UnitPrice = i.UnitPrice
            }).ToList()
        }, cancellationToken);

        order.AppliedPromotionCode = reservation.Code;
        order.AppliedPromotionId = reservation.PromotionId;
        order.DiscountAmount = reservation.DiscountAmount;

        // Map allocated line-item discounts back onto OrderItem rows (consuming duplicates in order).
        var linesByProduct = reservation.Lines
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => new Queue<DiscountCalculationLineDto>(g));

        foreach (var item in order.Items)
        {
            if (linesByProduct.TryGetValue(item.ProductId, out var queue) && queue.Count > 0)
            {
                var line = queue.Dequeue();
                item.DiscountAmount = line.DiscountAmount;
                item.DiscountedPrice = line.DiscountedUnitPrice;
            }
            else
            {
                item.DiscountAmount = 0m;
                item.DiscountedPrice = 0m;
            }
        }
    }

    private static List<OrderItem> ResolveReturnItemsToRestore(Order order, CreateReturnRequest request)
    {
        if (request.Items is null || request.Items.Count == 0)
        {
            return request.TotalRefund >= order.FinalAmount
                ? order.Items.ToList()
                : new List<OrderItem>();
        }

        var resolved = new List<OrderItem>(request.Items.Count);
        foreach (var returnItem in request.Items)
        {
            if (returnItem.Quantity <= 0m)
            {
                throw new ArgumentException($"Return item quantity for product {returnItem.ProductId} must be greater than zero.");
            }

            var matchingOrderItem = returnItem.OrderItemId > 0
                ? order.Items.FirstOrDefault(i => i.Id == returnItem.OrderItemId)
                : order.Items.FirstOrDefault(i => i.ProductId == returnItem.ProductId);

            if (matchingOrderItem is null)
            {
                throw new InvalidOperationException($"Return item for product ID {returnItem.ProductId} does not belong to order '{order.Id}'.");
            }

            if (returnItem.Quantity > matchingOrderItem.Quantity)
            {
                throw new InvalidOperationException($"Return quantity ({returnItem.Quantity}) exceeds ordered quantity ({matchingOrderItem.Quantity}) for product ID {matchingOrderItem.ProductId}.");
            }

            resolved.Add(new OrderItem
            {
                ProductId = matchingOrderItem.ProductId,
                Quantity = returnItem.Quantity,
                UnitPrice = matchingOrderItem.UnitPrice,
                ShelfId = matchingOrderItem.ShelfId,
                SpaceId = matchingOrderItem.SpaceId,
                BatchCode = matchingOrderItem.BatchCode
            });
        }

        return resolved;
    }

    private static string? ResolveOrderBranchId(Order order)
    {
        if (!string.IsNullOrWhiteSpace(order.BranchId)) return order.BranchId;
        var branchId = order.Payments?.Select(p => p.BranchId).FirstOrDefault(b => !string.IsNullOrWhiteSpace(b));
        return string.IsNullOrWhiteSpace(branchId) ? null : branchId.Trim();
    }

    private static string ResolvePaymentBranchId(string? requestedBranchId, string? fallbackBranchId) =>
        !string.IsNullOrWhiteSpace(requestedBranchId) ? requestedBranchId.Trim() : (fallbackBranchId ?? string.Empty);

    private static string ResolvePaymentAccountId(string? requestedAccountId, string? fallbackAccountId) =>
        !string.IsNullOrWhiteSpace(requestedAccountId) ? requestedAccountId.Trim() : (fallbackAccountId ?? string.Empty);

    private static PaymentMethod ParsePaymentMethod(string method) => Enum.TryParse<PaymentMethod>(method, true, out var parsed) ? parsed : PaymentMethod.OnlineGateway;

    private PaymentProvider ResolvePaymentProvider(string? providerKey)
    {
        var key = string.IsNullOrWhiteSpace(providerKey)
            ? (_gatewayOptions.DefaultProvider ?? "zarinpal")
            : providerKey;
        var normalized = key.Trim().Replace("_", string.Empty).Replace("-", string.Empty);
        return Enum.TryParse<PaymentProvider>(normalized, true, out var parsed) ? parsed : PaymentProvider.Zarinpal;
    }
    private static bool IsCredit(string? method) => NormalizePaymentMethod(method) == "credit";

    private static PaymentMethod MapPaymentMethod(string? method) => NormalizePaymentMethod(method) switch
    {
        "card" => PaymentMethod.Card,
        "bank_transfer" => PaymentMethod.BankTransfer,
        "online_gateway" => PaymentMethod.OnlineGateway,
        "wallet" => PaymentMethod.Wallet,
        "cheque" => PaymentMethod.Cheque,
        "credit" => PaymentMethod.Credit,
        _ => PaymentMethod.Cash
    };

    private static FinancePaymentMethod MapFinanceMethod(string? method) => NormalizePaymentMethod(method) switch
    {
        "card" => FinancePaymentMethod.Card,
        "bank_transfer" => FinancePaymentMethod.BankTransfer,
        "online_gateway" => FinancePaymentMethod.OnlineGateway,
        "wallet" => FinancePaymentMethod.Wallet,
        _ => FinancePaymentMethod.Cash
    };

    private static FinancePaymentMethod MapFinanceMethod(PaymentMethod method) => method switch
    {
        PaymentMethod.Card => FinancePaymentMethod.Card,
        PaymentMethod.BankTransfer => FinancePaymentMethod.BankTransfer,
        PaymentMethod.OnlineGateway => FinancePaymentMethod.OnlineGateway,
        PaymentMethod.Wallet or PaymentMethod.DigiPay or PaymentMethod.SnappPay => FinancePaymentMethod.Wallet,
        PaymentMethod.Cheque => FinancePaymentMethod.Cheque,
        _ => FinancePaymentMethod.Cash
    };

    private static string NormalizePaymentMethod(string? method) => (method ?? "cash").Trim().Replace("-", "_").ToLowerInvariant();
    private static string NormalizeTransactionId(string? transactionId) => string.IsNullOrWhiteSpace(transactionId) ? string.Empty : transactionId.Trim();

    private async Task<decimal> DeductInventoryForOrderAsync(IEnumerable<OrderItem> items)
    {
        var itemGroup = items
            .Where(i => (int)Math.Ceiling(i.Quantity) > 0)
            .ToList();

        if (itemGroup.Count == 0) return 0m;

        var productIds = itemGroup.Select(i => i.ProductId).Distinct().ToList();

        var allStocks = await _unitOfWork.ProductStocks.GetAllAsync(q => q
            .AsTracking()
            .Where(s => productIds.Contains(s.ProductId) && s.Quantity > 0)
            .Include(s => s.ProductInventoryBatch)
            .Include(s => s.Space)
            .Include(s => s.Shelf));

        var stocksByProduct = allStocks
            .GroupBy(s => s.ProductId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Validation Pass: Check total needed quantity per product against total available stock in memory.
        // On happy path, no additional product query is performed.
        // On failure, batch-fetch product names only for insufficient items.
        var totalNeededByProduct = itemGroup
            .GroupBy(i => i.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(i => (int)Math.Ceiling(i.Quantity)));

        var insufficientProductIds = new List<long>();
        (long ProductId, int TotalAvailable, int TotalNeeded)? firstInsufficient = null;

        foreach (var (productId, totalNeeded) in totalNeededByProduct)
        {
            if (totalNeeded <= 0) continue;

            var stocks = stocksByProduct.GetValueOrDefault(productId, new List<ProductStock>());
            var totalAvailable = stocks.Sum(s => s.AvailableQuantity);

            if (totalAvailable < totalNeeded)
            {
                insufficientProductIds.Add(productId);
                firstInsufficient ??= (productId, totalAvailable, totalNeeded);
            }
        }

        if (firstInsufficient.HasValue)
        {
            var (insufficientProductId, totalAvailable, requested) = firstInsufficient.Value;
            var products = await _unitOfWork.Products.GetAllAsync(p => insufficientProductIds.Contains(p.Id));
            var productNames = products.ToDictionary(p => p.Id, p => p.Name);

            var productName = productNames.TryGetValue(insufficientProductId, out var name) ? name : $"ID {insufficientProductId}";
            throw new InvalidOperationException($"Insufficient inventory for product '{productName}'. Available stock: {totalAvailable}, requested: {requested}.");
        }

        var totalCogs = 0m;

        // Deduction Pass
        foreach (var item in itemGroup)
        {
            var remainingQtyNeeded = (int)Math.Ceiling(item.Quantity);
            if (remainingQtyNeeded <= 0) continue;

            if (!stocksByProduct.TryGetValue(item.ProductId, out var stocks))
            {
                stocks = new List<ProductStock>();
            }

            var totalAvailable = stocks.Sum(s => s.AvailableQuantity);
            if (totalAvailable < remainingQtyNeeded)
            {
                var product = await _unitOfWork.Products.GetByIdAsync(item.ProductId);
                var productName = product?.Name ?? $"ID {item.ProductId}";
                throw new InvalidOperationException($"Insufficient inventory for product '{productName}'. Available stock: {totalAvailable}, requested: {remainingQtyNeeded}.");
            }

            var orderedStocks = stocks.OrderBy(s =>
            {
                if (item.ShelfId.HasValue && s.ShelfId == item.ShelfId.Value) return 0;
                if (item.SpaceId.HasValue && s.SpaceId == item.SpaceId.Value) return 1;
                return 2;
            })
            .ThenBy(s => s.ProductInventoryBatch != null ? s.ProductInventoryBatch.EffectiveDate : s.CreatedTime)
            .ThenBy(s => s.CreatedTime)
            .ThenBy(s => s.Id);

            foreach (var stock in orderedStocks)
            {
                if (remainingQtyNeeded <= 0) break;
                if (stock.Quantity <= 0) continue;

                var qtyFromThisStock = Math.Min(remainingQtyNeeded, stock.Quantity);
                stock.Quantity -= qtyFromThisStock;
                remainingQtyNeeded -= qtyFromThisStock;

                if (stock.ProductInventoryBatch != null)
                {
                    stock.ProductInventoryBatch.SoldQuantity += qtyFromThisStock;
                    totalCogs += ComputeBatchCostInCanonicalCurrency(stock.ProductInventoryBatch, qtyFromThisStock);
                }

                if (stock.Space != null)
                {
                    stock.Space.Used = Math.Max(0, stock.Space.Used - qtyFromThisStock);
                }

                if (stock.Shelf != null)
                {
                    stock.Shelf.Used = Math.Max(0, stock.Shelf.Used - qtyFromThisStock);
                }
            }
        }

        return totalCogs;
    }

    private async Task<decimal> RestoreInventoryForOrderAsync(IEnumerable<OrderItem> items)
    {
        var itemGroup = items
            .Where(i => (int)Math.Ceiling(i.Quantity) > 0)
            .ToList();

        if (itemGroup.Count == 0) return 0m;

        var productIds = itemGroup.Select(i => i.ProductId).Distinct().ToList();

        var allStocks = await _unitOfWork.ProductStocks.GetAllAsync(q => q
            .AsTracking()
            .Where(s => productIds.Contains(s.ProductId) && !s.IsDeleted)
            .Include(s => s.ProductInventoryBatch)
            .Include(s => s.Space)
            .Include(s => s.Shelf));

        var stocksByProduct = allStocks
            .GroupBy(s => s.ProductId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var totalRestoredCogs = 0m;

        foreach (var item in itemGroup)
        {
            var remainingQtyToRestore = (int)Math.Ceiling(item.Quantity);
            if (remainingQtyToRestore <= 0) continue;

            if (!stocksByProduct.TryGetValue(item.ProductId, out var stocks) || stocks.Count == 0)
            {
                continue;
            }

            var orderedStocks = stocks
                .OrderBy(s =>
                {
                    if (!string.IsNullOrWhiteSpace(item.BatchCode)
                        && s.ProductInventoryBatch != null
                        && string.Equals(s.ProductInventoryBatch.BatchNumber, item.BatchCode, StringComparison.OrdinalIgnoreCase)) return 0;
                    if (item.ShelfId.HasValue && s.ShelfId == item.ShelfId.Value) return 1;
                    if (item.SpaceId.HasValue && s.SpaceId == item.SpaceId.Value) return 2;
                    return 3;
                })
                .ThenByDescending(s => s.ProductInventoryBatch != null && s.ProductInventoryBatch.SoldQuantity > 0 ? 1 : 0)
                .ThenByDescending(s => s.ProductInventoryBatch != null ? s.ProductInventoryBatch.EffectiveDate : s.CreatedTime)
                .ThenByDescending(s => s.CreatedTime)
                .ThenBy(s => s.Id)
                .ToList();

            // First pass: restore against batches that still have SoldQuantity > 0 to reverse FIFO accurately.
            foreach (var stock in orderedStocks)
            {
                if (remainingQtyToRestore <= 0) break;
                if (stock.ProductInventoryBatch is null || stock.ProductInventoryBatch.SoldQuantity <= 0) continue;

                var qtyToRestore = Math.Min(remainingQtyToRestore, stock.ProductInventoryBatch.SoldQuantity);
                stock.Quantity += qtyToRestore;
                stock.ProductInventoryBatch.SoldQuantity -= qtyToRestore;
                remainingQtyToRestore -= qtyToRestore;

                totalRestoredCogs += ComputeBatchCostInCanonicalCurrency(stock.ProductInventoryBatch, qtyToRestore);

                if (stock.Space != null)
                {
                    stock.Space.Used += qtyToRestore;
                }

                if (stock.Shelf != null)
                {
                    stock.Shelf.Used += qtyToRestore;
                }
            }

            // Fallback pass: if remaining units exceed recorded SoldQuantity (e.g. legacy rows without batch tracking), restore to top matching stock.
            if (remainingQtyToRestore > 0)
            {
                var target = orderedStocks[0];
                target.Quantity += remainingQtyToRestore;
                if (target.ProductInventoryBatch != null)
                {
                    target.ProductInventoryBatch.SoldQuantity = Math.Max(0, target.ProductInventoryBatch.SoldQuantity - remainingQtyToRestore);
                    totalRestoredCogs += ComputeBatchCostInCanonicalCurrency(target.ProductInventoryBatch, remainingQtyToRestore);
                }
                if (target.Space != null)
                {
                    target.Space.Used += remainingQtyToRestore;
                }
                if (target.Shelf != null)
                {
                    target.Shelf.Used += remainingQtyToRestore;
                }
            }
        }

        return totalRestoredCogs;
    }

    private static decimal ComputeBatchCostInCanonicalCurrency(ProductInventoryBatch batch, int quantity)
    {
        if (batch.CostPrice <= 0m || quantity <= 0) return 0m;
        var batchCurrency = FinanceMoney.ParseCurrency(batch.Currency, FinanceCurrency.IRR);
        if (batchCurrency is not (FinanceCurrency.IRR or FinanceCurrency.IRT))
        {
            // Never mix foreign-currency batch costs (USD/EUR) into the canonical IRR ledger without an FX rate.
            return 0m;
        }
        var unitCostIrr = FinanceMoney.ToCanonical(batch.CostPrice, batchCurrency);
        return FinanceMoney.Normalize(unitCostIrr * quantity, FinanceMoney.CanonicalCurrency);
    }
}
