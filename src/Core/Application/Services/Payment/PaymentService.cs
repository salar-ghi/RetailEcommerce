using Application.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Application.Services;

public class PaymentService : IPaymentService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IMapper _mapper;
    private readonly IFinanceService _financeService;
    private readonly IReadOnlyDictionary<string, IPaymentGatewayProvider> _providers;
    private readonly PaymentGatewaysOptions _gatewayOptions;
    private readonly IBasketService? _basketService;
    private readonly IRedisCacheService? _cacheService;
    private readonly ILogger<PaymentService>? _logger;

    public PaymentService(
        IUnitOfWork unitOfWork,
        IMapper mapper,
        IFinanceService financeService,
        IEnumerable<IPaymentGatewayProvider>? gatewayProviders = null,
        IOptions<PaymentGatewaysOptions>? gatewayOptions = null,
        IBasketService? basketService = null,
        IRedisCacheService? cacheService = null,
        ILogger<PaymentService>? logger = null)
    {
        _unitOfWork = unitOfWork;
        _mapper = mapper;
        _financeService = financeService;
        _providers = (gatewayProviders ?? Array.Empty<IPaymentGatewayProvider>())
            .GroupBy(p => p.ProviderKey.Trim().ToLowerInvariant(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _gatewayOptions = gatewayOptions?.Value ?? new PaymentGatewaysOptions();
        _basketService = basketService;
        _cacheService = cacheService;
        _logger = logger;
    }

    public async Task<PaymentDto> CreatePaymentAsync(PaymentDto paymentDto)
    {
        var payment = _mapper.Map<Payment>(paymentDto);
        if (payment.Method == PaymentMethod.OnlineGateway && payment.Status == PaymentStatus.Completed)
        {
            throw new InvalidOperationException("Online gateway payments can only be completed via server-side gateway callback verification.");
        }
        payment.Id = Guid.NewGuid().ToString();
        payment.TransactionId = NormalizeTransactionId(payment.TransactionId);
        if (payment.PaymentDate == default) payment.PaymentDate = DateTime.UtcNow;
        payment.Amount = FinanceMoney.Normalize(payment.Amount, FinanceMoney.CanonicalCurrency);

        if (string.IsNullOrWhiteSpace(payment.BranchId) || string.IsNullOrWhiteSpace(payment.FinanceAccountId))
        {
            var onlineDefaults = await _financeService.ResolveOnlineStoreDefaultsAsync();
            if (string.IsNullOrWhiteSpace(payment.BranchId)) payment.BranchId = onlineDefaults?.BranchId ?? string.Empty;
            if (string.IsNullOrWhiteSpace(payment.FinanceAccountId)) payment.FinanceAccountId = onlineDefaults?.FinanceAccountId ?? string.Empty;
        }
        else
        {
            payment.BranchId = payment.BranchId.Trim();
            payment.FinanceAccountId = payment.FinanceAccountId.Trim();
        }

        if (payment.Status == PaymentStatus.Completed)
        {
            await _financeService.EnsureDefaultsAsync();
        }

        await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            await _unitOfWork.Payments.AddAsync(payment);
            await _unitOfWork.SaveChangesAsync();

            if (payment.Status == PaymentStatus.Completed)
            {
                await _financeService.RecordOrderPaymentAsync(new RecordOrderFinanceDto
                {
                    OrderId = payment.OrderId,
                    Amount = payment.Amount,
                    Currency = FinanceMoney.CanonicalCurrency,
                    PaymentId = payment.Id,
                    IdempotencyKey = $"order-payment:{payment.OrderId}:{payment.Id}",
                    FinanceAccountId = payment.FinanceAccountId,
                    PaymentMethod = MapPaymentMethod(payment.Method),
                    BranchId = string.IsNullOrWhiteSpace(payment.BranchId) ? null : payment.BranchId,
                    CounterpartyName = payment.Supplier?.Name
                }, ct);
            }

            return true;
        });

        return _mapper.Map<PaymentDto>(payment);
    }

    public async Task<PaymentDto> GetPaymentByIdAsync(string id)
    {
        var payment = await _unitOfWork.Payments.GetByIdAsync(id);
        return _mapper.Map<PaymentDto>(payment);
    }

    public async Task<IEnumerable<PaymentDto>> GetPaymentsByOrderIdAsync(string orderId)
    {
        var payments = await _unitOfWork.Payments.GetByOrderIdAsync(orderId);
        return _mapper.Map<IEnumerable<PaymentDto>>(payments);
    }

    public async Task<GatewaySessionDto> InitiateExistingPaymentAsync(
        string orderId,
        string paymentId,
        string? providerKey = null,
        string? customerEmail = null,
        string? customerMobile = null,
        CancellationToken cancellationToken = default)
    {
        var payment = await _unitOfWork.Payments.GetByIdForUpdateAsync(paymentId, cancellationToken)
            ?? throw new KeyNotFoundException($"Payment '{paymentId}' was not found.");

        if (!string.Equals(payment.OrderId, orderId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Payment '{paymentId}' does not belong to order '{orderId}'.");
        }

        var order = payment.Order
            ?? throw new KeyNotFoundException($"Order '{orderId}' was not found for payment '{paymentId}'.");

        if (order.Status is not (OrderStatus.PendingPayment or OrderStatus.PaymentFailed))
        {
            throw new InvalidOperationException($"Cannot initiate online payment for order '{order.Id}' in status '{order.Status}'.");
        }

        var provider = ResolveProvider(providerKey);
        var amount = FinanceMoney.Normalize(payment.Amount > 0m ? payment.Amount : order.FinalAmount, FinanceMoney.CanonicalCurrency);
        if (amount <= 0m)
        {
            throw new InvalidOperationException("Payment amount must be greater than zero.");
        }

        var expiresAt = payment.ExpiresAt ?? DateTime.UtcNow.AddMinutes(GetReservationMinutes());
        var callbackUrl = BuildCallbackUrl(provider.ProviderKey);

        var initResult = await provider.InitiatePaymentAsync(new GatewayInitRequest
        {
            OrderId = order.Id,
            PaymentId = payment.Id,
            Amount = amount,
            Currency = FinanceMoney.CanonicalCurrency,
            Description = $"Payment for order {order.Id}",
            CallbackUrl = callbackUrl,
            CustomerEmail = customerEmail,
            CustomerMobile = customerMobile
        }, cancellationToken);

        var now = DateTime.UtcNow;
        if (!initResult.Success || string.IsNullOrWhiteSpace(initResult.Authority) || string.IsNullOrWhiteSpace(initResult.PaymentUrl))
        {
            payment.Status = PaymentStatus.Failed;
            payment.Provider = provider.Provider;
            payment.ModifiedTime = now;
            order.Status = OrderStatus.PaymentFailed;
            order.ModifiedTime = now;
            await _unitOfWork.SaveChangesAsync();

            throw new InvalidOperationException(initResult.ErrorMessage ?? "Failed to initiate payment with gateway.");
        }

        payment.Provider = provider.Provider;
        payment.Authority = initResult.Authority.Trim();
        payment.TransactionId = initResult.Authority.Trim();
        payment.GatewayFee = initResult.Fee;
        payment.ExpiresAt = expiresAt;
        payment.ModifiedTime = now;
        await _unitOfWork.SaveChangesAsync();

        return new GatewaySessionDto
        {
            OrderId = order.Id,
            PaymentId = payment.Id,
            Provider = provider.ProviderKey,
            PaymentUrl = initResult.PaymentUrl,
            Authority = payment.Authority,
            ExpiresAt = expiresAt
        };
    }

    public async Task<GatewayCallbackResultDto> HandleGatewayCallbackAsync(
        string providerKey,
        string? authority,
        string? status,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(authority))
        {
            return BuildFailedCallback(orderId: null, paymentId: null, reason: "missing_authority");
        }

        var normalizedAuthority = authority.Trim();
        var payment = await _unitOfWork.Payments.GetByAuthorityAsync(normalizedAuthority, asNoTracking: false, cancellationToken);
        if (payment is null || payment.Order is null)
        {
            _logger?.LogWarning("Payment callback received for unknown authority {Authority}.", normalizedAuthority);
            return BuildFailedCallback(orderId: null, paymentId: null, reason: "payment_not_found");
        }

        var order = payment.Order;

        // Idempotency guard: if already Completed, return success without calling Verify or double-posting.
        if (payment.Status == PaymentStatus.Completed)
        {
            return new GatewayCallbackResultDto
            {
                Success = true,
                AlreadyProcessed = true,
                OrderId = order.Id,
                PaymentId = payment.Id,
                RefId = payment.RefId,
                RedirectUrl = BuildFrontendSuccessUrl(order.Id, payment.RefId)
            };
        }

        IPaymentGatewayProvider provider;
        try
        {
            provider = ResolveProvider(providerKey);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            return BuildFailedCallback(order.Id, payment.Id, "unsupported_provider");
        }

        if (payment.Provider != PaymentProvider.None && payment.Provider != provider.Provider)
        {
            _logger?.LogWarning(
                "Payment callback provider mismatch for payment {PaymentId}: expected {Expected}, got {Actual}.",
                payment.Id, payment.Provider, provider.Provider);
            return BuildFailedCallback(order.Id, payment.Id, "provider_mismatch");
        }

        if (order.Status == OrderStatus.Cancelled)
        {
            payment.Status = PaymentStatus.Failed;
            payment.ModifiedTime = DateTime.UtcNow;
            await _unitOfWork.SaveChangesAsync();
            return BuildFailedCallback(order.Id, payment.Id, "order_cancelled");
        }

        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(status.Trim(), "OK", StringComparison.OrdinalIgnoreCase))
        {
            var now = DateTime.UtcNow;
            payment.Status = PaymentStatus.Failed;
            payment.ModifiedTime = now;
            if (order.Status == OrderStatus.PendingPayment)
            {
                order.Status = OrderStatus.PaymentFailed;
                order.ModifiedTime = now;
            }
            await _unitOfWork.SaveChangesAsync();
            return BuildFailedCallback(order.Id, payment.Id, "cancelled");
        }

        // Strict server-side verification against gateway API using persisted order/payment amount.
        var verifyResult = await provider.VerifyPaymentAsync(new GatewayVerifyRequest
        {
            OrderId = order.Id,
            PaymentId = payment.Id,
            Authority = normalizedAuthority,
            ExpectedAmount = FinanceMoney.Normalize(payment.Amount, FinanceMoney.CanonicalCurrency),
            Currency = FinanceMoney.CanonicalCurrency
        }, cancellationToken);

        if (!verifyResult.IsVerified)
        {
            var now = DateTime.UtcNow;
            payment.Status = PaymentStatus.Failed;
            payment.ModifiedTime = now;
            if (order.Status == OrderStatus.PendingPayment)
            {
                order.Status = OrderStatus.PaymentFailed;
                order.ModifiedTime = now;
            }
            await _unitOfWork.SaveChangesAsync();

            var reason = string.IsNullOrWhiteSpace(verifyResult.RawCode) ? "verification_failed" : verifyResult.RawCode!;
            return BuildFailedCallback(order.Id, payment.Id, reason);
        }

        await _financeService.EnsureDefaultsAsync();
        var onlineDefaults = await _financeService.ResolveOnlineStoreDefaultsAsync(cancellationToken: cancellationToken);

        var (completedRefId, alreadyProcessed, customerId) = await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var trackedPayment = await _unitOfWork.Payments.GetByIdForUpdateAsync(payment.Id, ct)
                ?? throw new KeyNotFoundException($"Payment '{payment.Id}' was not found.");
            var trackedOrder = trackedPayment.Order;

            if (trackedPayment.Status == PaymentStatus.Completed)
            {
                return (trackedPayment.RefId, true, trackedOrder.CustomerId);
            }

            var now = DateTime.UtcNow;
            var branchId = string.IsNullOrWhiteSpace(trackedPayment.BranchId)
                ? (onlineDefaults?.BranchId ?? string.Empty)
                : trackedPayment.BranchId.Trim();
            var financeAccountId = string.IsNullOrWhiteSpace(trackedPayment.FinanceAccountId)
                ? (onlineDefaults?.FinanceAccountId ?? string.Empty)
                : trackedPayment.FinanceAccountId.Trim();

            trackedPayment.Status = PaymentStatus.Completed;
            trackedPayment.RefId = verifyResult.RefId;
            trackedPayment.TransactionId = !string.IsNullOrWhiteSpace(verifyResult.RefId)
                ? verifyResult.RefId!
                : normalizedAuthority;
            trackedPayment.CardPanMasked = verifyResult.CardPanMasked;
            if (verifyResult.Fee.HasValue)
            {
                trackedPayment.GatewayFee = verifyResult.Fee.Value;
            }
            trackedPayment.VerifiedAt = now;
            trackedPayment.PaymentDate = now;
            trackedPayment.BranchId = branchId;
            trackedPayment.FinanceAccountId = financeAccountId;
            trackedPayment.ModifiedTime = now;

            trackedOrder.Status = OrderStatus.Processing;
            trackedOrder.PaymentDate = now;
            trackedOrder.ModifiedTime = now;

            await _unitOfWork.SaveChangesAsync();

            await _financeService.RecordOrderPaymentAsync(new RecordOrderFinanceDto
            {
                OrderId = trackedOrder.Id,
                Amount = FinanceMoney.Normalize(trackedPayment.Amount, FinanceMoney.CanonicalCurrency),
                Currency = FinanceMoney.CanonicalCurrency,
                PaymentId = trackedPayment.Id,
                IdempotencyKey = $"order-payment:{trackedOrder.Id}:{trackedPayment.Id}",
                FinanceAccountId = financeAccountId,
                PaymentMethod = FinancePaymentMethod.OnlineGateway,
                BranchId = string.IsNullOrWhiteSpace(branchId) ? null : branchId,
                CounterpartyId = trackedOrder.CustomerId
            }, ct);

            return (trackedPayment.RefId, false, trackedOrder.CustomerId);
        }, cancellationToken);

        if (!alreadyProcessed)
        {
            if (_basketService is not null && !string.IsNullOrWhiteSpace(customerId))
            {
                await _basketService.ClearBasketAsync(customerId);
            }
            if (_cacheService is not null)
            {
                await _cacheService.RemoveCachedDataAsync(order.Id);
            }
        }

        return new GatewayCallbackResultDto
        {
            Success = true,
            AlreadyProcessed = alreadyProcessed,
            OrderId = order.Id,
            PaymentId = payment.Id,
            RefId = completedRefId,
            RedirectUrl = BuildFrontendSuccessUrl(order.Id, completedRefId)
        };
    }

    public async Task<RetryPaymentResponseDto> RetryOrderPaymentAsync(
        string orderId,
        string currentUserId,
        string? providerKey = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(currentUserId))
        {
            throw new UnauthorizedAccessException("Authentication is required.");
        }

        var orders = await _unitOfWork.Orders.GetAllAsync(q => q
            .AsTracking()
            .Where(o => o.Id == orderId && !o.IsDeleted)
            .Include(o => o.Items)
            .Include(o => o.Payments)
            .Include(o => o.Customer));

        var order = orders.FirstOrDefault()
            ?? throw new KeyNotFoundException($"Order '{orderId}' was not found.");

        if (!string.Equals(order.CustomerId, currentUserId.Trim(), StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("You are not authorized to retry payment for this order.");
        }

        if (order.Payments.Any(p => p.Status == PaymentStatus.Completed))
        {
            throw new InvalidOperationException("Order has already been paid.");
        }

        if (order.Status is not (OrderStatus.PendingPayment or OrderStatus.PaymentFailed))
        {
            throw new InvalidOperationException($"Cannot retry payment for order '{order.Id}' in status '{order.Status}'.");
        }

        if (order.Items.Count == 0)
        {
            throw new InvalidOperationException("Order has no items.");
        }

        var productIds = order.Items.Select(i => i.ProductId).Distinct().ToList();
        var activeProductsCount = await _unitOfWork.Products.GetAllAsync(p => productIds.Contains(p.Id) && !p.IsDeleted && p.IsActive);
        if (activeProductsCount.Count() != productIds.Count)
        {
            throw new InvalidOperationException("One or more products in this order are no longer available.");
        }

        var amount = FinanceMoney.Normalize(order.FinalAmount, FinanceMoney.CanonicalCurrency);
        if (amount <= 0m)
        {
            throw new InvalidOperationException("Order final amount must be greater than zero.");
        }

        var provider = ResolveProvider(providerKey);
        var onlineDefaults = await _financeService.ResolveOnlineStoreDefaultsAsync(cancellationToken: cancellationToken);
        var branchId = !string.IsNullOrWhiteSpace(order.BranchId)
            ? order.BranchId!
            : (onlineDefaults?.BranchId ?? string.Empty);
        var financeAccountId = onlineDefaults?.FinanceAccountId
            ?? order.Payments.Select(p => p.FinanceAccountId).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))
            ?? string.Empty;

        var now = DateTime.UtcNow;
        var expiresAt = now.AddMinutes(GetReservationMinutes());

        // Supersede prior Pending gateway sessions so stale authorities cannot be verified later.
        foreach (var existingPending in order.Payments.Where(p => p.Status == PaymentStatus.Pending && p.Method == PaymentMethod.OnlineGateway))
        {
            existingPending.Status = PaymentStatus.Failed;
            existingPending.ModifiedTime = now;
        }

        var newPayment = new Payment
        {
            Id = Guid.NewGuid().ToString(),
            OrderId = order.Id,
            Amount = amount,
            Method = PaymentMethod.OnlineGateway,
            Provider = provider.Provider,
            Status = PaymentStatus.Pending,
            PaymentDate = now,
            ExpiresAt = expiresAt,
            TransactionId = string.Empty,
            BranchId = branchId,
            FinanceAccountId = financeAccountId,
            RowVersion = Array.Empty<byte>(),
            CreatedTime = now,
            ModifiedTime = now
        };

        await _unitOfWork.Payments.AddAsync(newPayment);
        order.Status = OrderStatus.PendingPayment;
        order.ModifiedTime = now;
        await _unitOfWork.SaveChangesAsync();

        var session = await InitiateExistingPaymentAsync(
            order.Id,
            newPayment.Id,
            provider.ProviderKey,
            order.Customer?.Email,
            order.Customer?.PhoneNumber,
            cancellationToken);

        return new RetryPaymentResponseDto
        {
            OrderId = session.OrderId,
            PaymentId = session.PaymentId,
            Provider = session.Provider,
            PaymentUrl = session.PaymentUrl,
            Authority = session.Authority,
            ExpiresAt = session.ExpiresAt
        };
    }

    public async Task<OrderPaymentStatusDto> GetOrderPaymentStatusAsync(
        string orderId,
        string currentUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(currentUserId))
        {
            throw new UnauthorizedAccessException("Authentication is required.");
        }

        var orders = await _unitOfWork.Orders.GetAllAsync(q => q
            .AsNoTracking()
            .Where(o => o.Id == orderId && !o.IsDeleted)
            .Include(o => o.Items)
            .Include(o => o.Payments));

        var order = orders.FirstOrDefault()
            ?? throw new KeyNotFoundException($"Order '{orderId}' was not found.");

        if (!string.Equals(order.CustomerId, currentUserId.Trim(), StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("You are not authorized to view payment status for this order.");
        }

        var completedPayment = order.Payments
            .Where(p => p.Status == PaymentStatus.Completed)
            .OrderByDescending(p => p.VerifiedAt ?? p.PaymentDate)
            .FirstOrDefault();

        var latestPayment = completedPayment
            ?? order.Payments
                .OrderByDescending(p => p.CreatedTime)
                .ThenByDescending(p => p.PaymentDate)
                .FirstOrDefault();

        return new OrderPaymentStatusDto
        {
            OrderId = order.Id,
            OrderStatus = order.Status.ToString(),
            PaymentStatus = latestPayment?.Status.ToString() ?? PaymentStatus.Pending.ToString(),
            RefId = latestPayment?.RefId,
            Authority = latestPayment?.Authority,
            PaidAt = completedPayment is null ? null : (completedPayment.VerifiedAt ?? completedPayment.PaymentDate),
            Amount = latestPayment?.Amount ?? order.FinalAmount,
            CanRetry = completedPayment is null && order.Status is OrderStatus.PendingPayment or OrderStatus.PaymentFailed
        };
    }

    private IPaymentGatewayProvider ResolveProvider(string? providerKey)
    {
        var key = string.IsNullOrWhiteSpace(providerKey)
            ? (_gatewayOptions.DefaultProvider ?? "zarinpal")
            : providerKey;
        key = key.Trim().ToLowerInvariant();

        if (_providers.TryGetValue(key, out var provider))
        {
            return provider;
        }

        throw new NotSupportedException($"Payment gateway provider '{key}' is not registered.");
    }

    private int GetReservationMinutes() =>
        _gatewayOptions.ReservationMinutes > 0 ? _gatewayOptions.ReservationMinutes : 15;

    private string BuildCallbackUrl(string providerKey)
    {
        var baseUrl = string.IsNullOrWhiteSpace(_gatewayOptions.Zarinpal?.CallbackBaseUrl)
            ? "https://localhost:7001"
            : _gatewayOptions.Zarinpal.CallbackBaseUrl.TrimEnd('/');
        return $"{baseUrl}/api/payments/callback/{Uri.EscapeDataString(providerKey)}";
    }

    private string BuildFrontendSuccessUrl(string orderId, string? refId)
    {
        var baseUrl = string.IsNullOrWhiteSpace(_gatewayOptions.Zarinpal?.FrontendResultUrl)
            ? "http://localhost:8080/payment/result"
            : _gatewayOptions.Zarinpal.FrontendResultUrl.Trim();
        var sep = baseUrl.Contains('?') ? "&" : "?";
        return $"{baseUrl}{sep}orderId={Uri.EscapeDataString(orderId)}&status=success&refId={Uri.EscapeDataString(refId ?? string.Empty)}";
    }

    private GatewayCallbackResultDto BuildFailedCallback(string? orderId, string? paymentId, string reason)
    {
        var baseUrl = string.IsNullOrWhiteSpace(_gatewayOptions.Zarinpal?.FrontendResultUrl)
            ? "http://localhost:8080/payment/result"
            : _gatewayOptions.Zarinpal.FrontendResultUrl.Trim();
        var sep = baseUrl.Contains('?') ? "&" : "?";
        var url = $"{baseUrl}{sep}orderId={Uri.EscapeDataString(orderId ?? string.Empty)}&status=failed&reason={Uri.EscapeDataString(reason)}";

        return new GatewayCallbackResultDto
        {
            Success = false,
            OrderId = orderId,
            PaymentId = paymentId,
            Reason = reason,
            RedirectUrl = url
        };
    }

    private static string NormalizeTransactionId(string? transactionId) => string.IsNullOrWhiteSpace(transactionId) ? string.Empty : transactionId.Trim();

    private static FinancePaymentMethod MapPaymentMethod(PaymentMethod method) => method switch
    {
        PaymentMethod.Card => FinancePaymentMethod.Card,
        PaymentMethod.OnlineGateway => FinancePaymentMethod.OnlineGateway,
        PaymentMethod.BankTransfer => FinancePaymentMethod.BankTransfer,
        PaymentMethod.DigiPay => FinancePaymentMethod.Wallet,
        PaymentMethod.SnappPay => FinancePaymentMethod.Wallet,
        PaymentMethod.Wallet => FinancePaymentMethod.Wallet,
        _ => FinancePaymentMethod.Cash
    };
}
