using Domain.ValueObjects;

namespace Application.Services;

public class OrderService : IOrderService
{
    private const string DefaultBranchId = "default-branch";
    private const string DefaultFinanceAccountId = "default-cash";
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRedisCacheService _cacheService;
    private readonly IBasketService _basketService;
    private readonly IMapper _mapper;
    private readonly IFinanceService _financeService;

    public OrderService(IUnitOfWork unitOfWork,
        IBasketService basketService,
        IMapper mapper,
        IRedisCacheService cacheService,
        IFinanceService financeService)
    {
        _unitOfWork = unitOfWork;
        _basketService = basketService;
        _cacheService = cacheService;
        _mapper = mapper;
        _financeService = financeService;
    }

    public async Task<OrderDto> CreateStorefrontOrderAsync(CreateStorefrontOrderRequest request)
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
        var total = request.Items.Sum(item => item.Quantity * item.Price);
        var order = new Order
        {
            Id = Guid.NewGuid().ToString(),
            CustomerId = request.UserId.Trim(),
            CreatedTime = DateTime.UtcNow,
            Status = OrderStatus.Pending,
            Source = OrderSource.Storefront,
            Notes = request.Notes?.Trim() ?? string.Empty,
            RowVersion = Array.Empty<byte>(),
            ShippingAddress = shippingAddress,
            ShippingLatitude = coordinates?.Latitude,
            ShippingLongitude = coordinates?.Longitude,
            Items = request.Items.Select(item => new OrderItem { ProductId = item.ProductId, Quantity = item.Quantity, UnitPrice = item.Price }).ToList(),
            Payments = new List<Payment> { new() { Id = Guid.NewGuid().ToString(), Amount = total, Method = method, Status = PaymentStatus.Pending, PaymentDate = DateTime.UtcNow, TransactionId = string.Empty, FinanceAccountId = DefaultFinanceAccountId, BranchId = DefaultBranchId, RowVersion = Array.Empty<byte>() } }
        };

        await _unitOfWork.Orders.AddAsync(order);
        await DeductInventoryForOrderAsync(order.Items);
        await _unitOfWork.SaveChangesAsync();

        var orderDto = _mapper.Map<OrderDto>(order);
        await _cacheService.SetCachedDataAsync(order.Id, orderDto, TimeSpan.FromHours(3));
        await _basketService.ClearBasketAsync(request.UserId);
        return orderDto;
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

        var customerId = await ResolveCustomerAsync(request, coordinates);
        var subtotal = request.Items.Sum(i => i.TotalPrice > 0 ? i.TotalPrice : i.Quantity * i.UnitPrice);
        var finalTotal = request.FinalTotal > 0 ? request.FinalTotal : subtotal - request.DiscountAmount;
        var paid = request.Payments.Where(p => !IsCredit(p.Method)).Sum(p => p.Amount);

        var shippingAddress = CreateShippingAddress(
            request.ShippingAddress,
            fallbackAddressLine1: request.CustomerAddress,
            coordinates: coordinates);

        var order = new Order
        {
            Id = Guid.NewGuid().ToString(),
            CustomerId = customerId,
            CreatedTime = DateTime.UtcNow,
            Status = paid >= finalTotal ? OrderStatus.Processing : OrderStatus.Pending,
            Source = ResolveOrderSource(request.Channel),
            DiscountAmount = request.DiscountAmount,
            Notes = request.Notes?.Trim() ?? string.Empty,
            RowVersion = Array.Empty<byte>(),
            ShippingAddress = shippingAddress,
            ShippingLatitude = coordinates?.Latitude,
            ShippingLongitude = coordinates?.Longitude,
            Items = request.Items.Select(i => new OrderItem
            {
                ProductId = i.ProductId,
                Quantity = i.Quantity,
                UnitPrice = i.UnitPrice,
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
            }).ToList(),
            Payments = request.Payments.Select(p => new Payment { Id = Guid.NewGuid().ToString(), Amount = p.Amount, Method = MapPaymentMethod(p.Method), Status = p.Status, TransactionId = NormalizeTransactionId(p.GatewayTxnId), DueDate = p.DueDate, FinanceAccountId = NormalizeFinanceAccountId(p.FinanceAccountId), BranchId = NormalizeBranchId(p.BranchId), PaymentDate = DateTime.UtcNow, RowVersion = Array.Empty<byte>() }).ToList()
        };

        await _unitOfWork.Orders.AddAsync(order);
        await DeductInventoryForOrderAsync(order.Items);
        await _unitOfWork.SaveChangesAsync();
        await SyncPaymentsToFinanceAsync(order, request.Payments);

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
    public async Task<IEnumerable<OrderDto>> ListReturnsAsync() => _mapper.Map<IEnumerable<OrderDto>>(await _unitOfWork.Orders.GetAllAsync(q => q.Where(o => o.Status == OrderStatus.Returned || o.Status == OrderStatus.PartiallyReturned).Include(o => o.Customer).Include(o => o.Items).ThenInclude(i => i.Product).Include(o => o.Payments)));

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
        var order = await LoadOrderForUpdateAsync(orderId);
        if (order.Status is OrderStatus.Shipped or OrderStatus.Delivered) throw new InvalidOperationException("Cannot cancel a shipped or delivered order.");
        order.Status = OrderStatus.Cancelled;
        await _unitOfWork.SaveChangesAsync();
        await _cacheService.RemoveCachedDataAsync(order.Id);
    }

    public async Task CreateReturnAsync(CreateReturnRequest request)
    {
        var order = await LoadOrderForUpdateAsync(request.OrderId);
        order.Status = request.TotalRefund >= order.TotalAmount ? OrderStatus.Returned : OrderStatus.PartiallyReturned;
        await _unitOfWork.SaveChangesAsync();
        await SyncRefundsToFinanceAsync(order, request);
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
        "approved" => OrderStatus.Processing,
        "processing" => OrderStatus.Processing,
        "rejected" => OrderStatus.Rejected,
        "shipped" => OrderStatus.Shipped,
        "delivered" => OrderStatus.Delivered,
        "completed" => OrderStatus.Completed,
        "cancelled" or "canceled" => OrderStatus.Cancelled,
        "returned" => OrderStatus.Returned,
        "partially_returned" => OrderStatus.PartiallyReturned,
        _ => throw new ArgumentException($"Unsupported order status '{status}'.")
    };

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

    private async Task SyncPaymentsToFinanceAsync(Order order, IEnumerable<OrderPaymentSplitDto> splits)
    {
        var dtos = splits
            .Where(s => !IsCredit(s.Method) && s.Status == PaymentStatus.Completed)
            .Select(split => new RecordOrderFinanceDto
            {
                OrderId = order.Id,
                FinanceAccountId = NormalizeFinanceAccountId(split.FinanceAccountId),
                BranchId = NormalizeBranchId(split.BranchId),
                PaymentMethod = MapFinanceMethod(split.Method),
                CounterpartyId = order.CustomerId,
                CounterpartyName = order.Customer?.FirstName
            })
            .ToList();

        if (dtos.Count > 0)
        {
            await _financeService.RecordOrderPaymentsAsync(dtos);
        }
    }

    private async Task SyncRefundsToFinanceAsync(Order order, CreateReturnRequest request)
    {
        var dtos = request.Refunds
            .Where(s => !IsCredit(s.Method))
            .Select(refund => new RecordOrderFinanceDto
            {
                OrderId = order.Id,
                FinanceAccountId = NormalizeFinanceAccountId(refund.FinanceAccountId),
                BranchId = NormalizeBranchId(refund.BranchId),
                PaymentMethod = MapFinanceMethod(refund.Method),
                CounterpartyId = order.CustomerId,
                CounterpartyName = order.Customer?.FirstName
            })
            .ToList();

        if (dtos.Count > 0)
        {
            await _financeService.RecordOrderPaymentsAsync(dtos);
        }
    }

    private static PaymentMethod ParsePaymentMethod(string method) => Enum.TryParse<PaymentMethod>(method, true, out var parsed) ? parsed : PaymentMethod.OnlineGateway;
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

    private static string NormalizePaymentMethod(string? method) => (method ?? "cash").Trim().Replace("-", "_").ToLowerInvariant();
    private static string NormalizeBranchId(string? branchId) => string.IsNullOrWhiteSpace(branchId) ? DefaultBranchId : branchId.Trim();
    private static string NormalizeFinanceAccountId(string? financeAccountId) => string.IsNullOrWhiteSpace(financeAccountId) ? DefaultFinanceAccountId : financeAccountId.Trim();
    private static string NormalizeTransactionId(string? transactionId) => string.IsNullOrWhiteSpace(transactionId) ? string.Empty : transactionId.Trim();

    private async Task DeductInventoryForOrderAsync(IEnumerable<OrderItem> items)
    {
        var itemGroup = items
            .Where(i => (int)Math.Ceiling(i.Quantity) > 0)
            .ToList();

        if (itemGroup.Count == 0) return;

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
    }
}
