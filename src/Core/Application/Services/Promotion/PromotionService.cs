using System.Globalization;
using Application.Common;

namespace Application.Services;

public class PromotionService : IPromotionService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRedisCacheService _cacheService;
    private readonly IMapper _mapper;
    private const string ActivePromotionsKey = "ActivePromotions";

    public PromotionService(IUnitOfWork unitOfWork, IMapper mapper, IRedisCacheService cacheService)
    {
        _unitOfWork = unitOfWork;
        _cacheService = cacheService;
        _mapper = mapper;
    }

    public async Task<PromotionDto> GetPromotionAsync(int promotionId)
    {
        var promotion = await _unitOfWork.Promotions.GetPromotionWithDetailsAsync(promotionId);
        if (promotion == null)
        {
            throw new KeyNotFoundException($"Promotion with ID {promotionId} not found.");
        }

        return _mapper.Map<PromotionDto>(promotion);
    }

    public async Task<IEnumerable<PromotionDto>> GetActivePromotionsAsync()
    {
        var cachedPromotions = await _cacheService.GetCachedDataAsync<List<PromotionDto>>(ActivePromotionsKey);
        if (cachedPromotions != null)
        {
            return cachedPromotions;
        }

        var promotions = (await _unitOfWork.Promotions.GetActivePromotionsAsync()).ToList();
        var promotionDtos = _mapper.Map<List<PromotionDto>>(promotions);
        await _cacheService.SetCachedDataAsync(ActivePromotionsKey, promotionDtos, TimeSpan.FromHours(5));
        return promotionDtos;
    }

    public async Task<IEnumerable<PromotionDiscountDto>> GetAllDiscountsAsync()
    {
        var promotions = (await _unitOfWork.Promotions.GetPromotionsWithDetailsAsync()).ToList();
        var dtos = promotions.Select(ToDiscountDto).ToList();
        await PopulateScopeLabelsAsync(dtos);
        return dtos;
    }

    public async Task<PromotionDiscountDto> GetDiscountAsync(int discountId)
    {
        var promotion = await GetPromotionOrThrowAsync(discountId);
        var dto = ToDiscountDto(promotion);
        await PopulateScopeLabelsAsync(new[] { dto });
        return dto;
    }

    public async Task<PromotionDiscountDto> CreateDiscountAsync(CreateDiscountRequestDto request)
    {
        ValidateCreateRequest(request);

        var normalizedCode = NormalizeCode(request.Code);
        if (await _unitOfWork.Promotions.PromotionCodeExistsAsync(normalizedCode))
        {
            throw new InvalidOperationException($"Discount code '{normalizedCode}' already exists.");
        }

        var mergedScope = MergeScope(
            request.Scope,
            request.ProductIds,
            request.CategoryIds,
            request.BrandIds,
            request.UserIds,
            request.RoleIds,
            request.BranchIds);

        var promotion = new Promotion
        {
            Code = normalizedCode,
            Name = normalizedCode,
            Description = request.Description ?? string.Empty,
            StartDate = NormalizeDate(request.StartDate),
            EndDate = NormalizeDate(request.EndDate),
            IsEnabled = request.IsActive,
            Scope = ParseScope(mergedScope.Type),
            Channel = ParseChannel(request.Channel),
            MaxDiscountAmount = NormalizeOptionalPositive(request.MaxDiscountAmount, "Max discount amount"),
            PerUserMaxUsage = request.PerUserMaxUsage,
            IsStackable = request.IsStackable,
            Priority = request.Priority,
            Discounts = new List<Discount>
            {
                new()
                {
                    Type = ParseDiscountType(request.DiscountType),
                    Value = request.Amount,
                    MaxUsage = request.MaxUsage,
                    UsedCount = 0
                }
            }
        };

        ApplyTargetMappings(
            promotion,
            mergedScope.ProductIds,
            mergedScope.CategoryIds,
            mergedScope.BrandIds,
            mergedScope.UserIds,
            mergedScope.RoleIds,
            mergedScope.BranchIds);
        SetMinimumOrderCondition(promotion, request.MinimumOrder);

        await _unitOfWork.Promotions.AddAsync(promotion);
        await _unitOfWork.SaveChangesAsync();
        await _cacheService.RemoveCachedDataAsync(ActivePromotionsKey);

        var createdDto = ToDiscountDto(promotion);
        await PopulateScopeLabelsAsync(new[] { createdDto });
        return createdDto;
    }

    public async Task<PromotionDiscountDto> UpdateDiscountAsync(int discountId, UpdateDiscountRequestDto request)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));

        var promotion = await GetPromotionOrThrowAsync(discountId, asNoTracking: false);
        var discount = GetPrimaryDiscount(promotion);

        if (!string.IsNullOrWhiteSpace(request.Code) && !NormalizeCode(request.Code).Equals(promotion.Code, StringComparison.OrdinalIgnoreCase))
        {
            var existingPromotion = await _unitOfWork.Promotions.GetPromotionByCodeAsync(request.Code);
            if (existingPromotion != null && existingPromotion.Id != promotion.Id)
            {
                throw new InvalidOperationException($"Discount code '{request.Code}' already exists.");
            }

            promotion.Code = NormalizeCode(request.Code);
            promotion.Name = NormalizeCode(request.Code);
        }

        if (!string.IsNullOrWhiteSpace(request.DiscountType))
        {
            discount.Type = ParseDiscountType(request.DiscountType);
        }

        if (request.Amount.HasValue)
        {
            ValidateAmount(request.Amount.Value, discount.Type);
            discount.Value = request.Amount.Value;
        }

        if (request.MaxDiscountAmount.HasValue)
        {
            promotion.MaxDiscountAmount = NormalizeOptionalPositive(request.MaxDiscountAmount, "Max discount amount");
        }

        if (request.PerUserMaxUsage.HasValue)
        {
            if (request.PerUserMaxUsage.Value <= 0) throw new ArgumentException("Per-user max usage must be greater than zero.");
            promotion.PerUserMaxUsage = request.PerUserMaxUsage;
        }

        if (request.StartDate.HasValue)
        {
            promotion.StartDate = NormalizeDate(request.StartDate.Value);
        }

        if (request.EndDate.HasValue)
        {
            promotion.EndDate = NormalizeDate(request.EndDate.Value);
        }

        if (promotion.EndDate < promotion.StartDate)
        {
            throw new ArgumentException("End date must be on or after start date.");
        }

        if (request.MaxUsage.HasValue)
        {
            if (request.MaxUsage.Value <= 0) throw new ArgumentException("Max usage must be greater than zero.");
            discount.MaxUsage = request.MaxUsage;
        }

        if (request.Description != null)
        {
            promotion.Description = request.Description;
        }

        if (request.IsActive.HasValue)
        {
            promotion.IsEnabled = request.IsActive.Value;
        }

        if (!string.IsNullOrWhiteSpace(request.Channel))
        {
            promotion.Channel = ParseChannel(request.Channel);
        }

        if (request.IsStackable.HasValue)
        {
            promotion.IsStackable = request.IsStackable.Value;
        }

        if (request.Priority.HasValue)
        {
            promotion.Priority = request.Priority.Value;
        }

        var hasScopeUpdate = request.Scope != null
                             || request.ProductIds != null
                             || request.CategoryIds != null
                             || request.BrandIds != null
                             || request.UserIds != null
                             || request.RoleIds != null
                             || request.BranchIds != null;

        if (hasScopeUpdate)
        {
            var mergedScope = MergeScope(
                request.Scope,
                request.ProductIds,
                request.CategoryIds,
                request.BrandIds,
                request.UserIds,
                request.RoleIds,
                request.BranchIds,
                fallbackType: ToClientScope(promotion.Scope));

            promotion.Scope = ParseScope(mergedScope.Type);

            ApplyTargetMappings(
                promotion,
                request.Scope != null ? mergedScope.ProductIds : request.ProductIds,
                request.Scope != null ? mergedScope.CategoryIds : request.CategoryIds,
                request.Scope != null ? mergedScope.BrandIds : request.BrandIds,
                request.Scope != null ? mergedScope.UserIds : request.UserIds,
                request.Scope != null ? mergedScope.RoleIds : request.RoleIds,
                request.Scope != null ? mergedScope.BranchIds : request.BranchIds);
        }

        if (request.MinimumOrder.HasValue)
        {
            SetMinimumOrderCondition(promotion, request.MinimumOrder);
        }

        promotion.ModifiedTime = DateTime.UtcNow;

        await _unitOfWork.Promotions.UpdateAsync(promotion);
        await _unitOfWork.SaveChangesAsync();
        await _cacheService.RemoveCachedDataAsync(ActivePromotionsKey);

        var updatedDto = ToDiscountDto(promotion);
        await PopulateScopeLabelsAsync(new[] { updatedDto });
        return updatedDto;
    }

    public async Task DeleteDiscountAsync(int discountId)
    {
        var promotion = await GetPromotionOrThrowAsync(discountId, asNoTracking: false);
        await _unitOfWork.Promotions.DeleteAsync(promotion);
        await _unitOfWork.SaveChangesAsync();
        await _cacheService.RemoveCachedDataAsync(ActivePromotionsKey);
    }

    public async Task<DiscountCalculationResultDto> CalculateDiscountAsync(DiscountCalculationRequestDto request)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.Code)) throw new ArgumentException("کد تخفیف الزامی است.");

        var channel = ParseOptionalChannel(request.Channel);
        return await EvaluateDiscountInternalAsync(
            request.Code,
            request.OrderTotal,
            request.Items ?? new List<DiscountCalculationItemDto>(),
            request.UserId,
            channel,
            request.BranchId,
            request.IncludeSubcategories,
            CancellationToken.None);
    }

    public async Task<DiscountReservationResultDto> ValidateAndReserveDiscountAsync(
        ReserveDiscountRequestDto request,
        CancellationToken cancellationToken = default)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.OrderId)) throw new ArgumentException("Order ID is required.");
        if (string.IsNullOrWhiteSpace(request.Code)) throw new ArgumentException("کد تخفیف الزامی است.");

        var promoChannel = MapOrderChannel(request.Channel);
        var eval = await EvaluateDiscountInternalAsync(
            request.Code,
            orderTotal: 0m,
            request.Items ?? new List<DiscountCalculationItemDto>(),
            request.UserId,
            promoChannel,
            request.BranchId,
            request.IncludeSubcategories,
            cancellationToken);

        if (!eval.IsApplicable || !eval.PromotionId.HasValue || !eval.DiscountId.HasValue)
        {
            throw new InvalidOperationException(eval.Message);
        }

        var incremented = await _unitOfWork.Promotions.TryIncrementDiscountUsageAsync(eval.DiscountId.Value, cancellationToken);
        if (!incremented)
        {
            throw new InvalidOperationException("ظرفیت استفاده از این کد تخفیف به پایان رسیده است.");
        }

        await _unitOfWork.Promotions.AddOrderPromotionAsync(new OrderPromotion
        {
            OrderId = request.OrderId,
            PromotionId = eval.PromotionId.Value
        }, cancellationToken);

        if (!string.IsNullOrWhiteSpace(request.UserId))
        {
            await _unitOfWork.Promotions.AddRedemptionAsync(new PromotionRedemption
            {
                Id = Guid.NewGuid().ToString(),
                PromotionId = eval.PromotionId.Value,
                DiscountId = eval.DiscountId.Value,
                OrderId = request.OrderId,
                UserId = request.UserId.Trim(),
                DiscountAmount = eval.DiscountAmount,
                RedeemedAt = DateTime.UtcNow
            }, cancellationToken);
        }

        return new DiscountReservationResultDto
        {
            PromotionId = eval.PromotionId.Value,
            DiscountId = eval.DiscountId.Value,
            Code = eval.Code,
            Subtotal = eval.Subtotal,
            EligibleSubtotal = eval.EligibleSubtotal,
            DiscountAmount = eval.DiscountAmount,
            Lines = eval.Lines
        };
    }

    public async Task ReleaseOrderDiscountAsync(string orderId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(orderId)) return;
        await _unitOfWork.Promotions.ReleaseOrderPromotionsAsync(orderId, cancellationToken);
    }

    public async Task ApplyPromotionsToOrderAsync(Order order)
    {
        if (order == null) throw new ArgumentNullException(nameof(order));

        var activePromotions = await _unitOfWork.Promotions.GetActivePromotionsAsync();
        var subtotal = GetOrderSubtotal(order);
        var bestDiscount = activePromotions
            .Where(p => p.Scope is PromotionScope.Order or PromotionScope.Sitewide or PromotionScope.All)
            .Where(p => GetBaseApplicabilityMessage(p) == null && CheckMinimumOrder(p, subtotal) == null && CheckConditions(order, p.Conditions))
            .Select(p => CalculateDiscountAmount(subtotal, p, GetPrimaryDiscount(p)))
            .DefaultIfEmpty(0)
            .Max();

        order.DiscountAmount = Math.Min(subtotal, bestDiscount);
        await _unitOfWork.SaveChangesAsync();
    }

    public async Task ApplyPromotionsToProductAsync(Product product)
    {
        if (product == null) throw new ArgumentNullException(nameof(product));

        var activePromotions = await _unitOfWork.Promotions.GetActivePromotionsAsync();
        var applicablePromotions = activePromotions.Where(p =>
            p.Scope is PromotionScope.Product or PromotionScope.Category or PromotionScope.Brand or PromotionScope.Sitewide or PromotionScope.All);

        foreach (var promotion in applicablePromotions)
        {
            CheckConditions(product, promotion.Conditions);
        }

        await Task.CompletedTask;
    }

    private async Task<DiscountCalculationResultDto> EvaluateDiscountInternalAsync(
        string code,
        decimal orderTotal,
        List<DiscountCalculationItemDto> requestedItems,
        string? userId,
        PromotionChannel? channel,
        string? branchId,
        bool includeSubcategories,
        CancellationToken cancellationToken)
    {
        var normalizedCode = NormalizeCode(code);
        var promotion = await _unitOfWork.Promotions.GetPromotionByCodeAsync(normalizedCode);

        // Load authoritative Product rows (price, CategoryId, BrandId) from DB; never trust client values.
        var (linesLoaded, authLines, loadError) = await LoadAuthoritativeLinesAsync(requestedItems);
        var subtotal = linesLoaded
            ? authLines.Sum(l => l.LineSubtotal)
            : Math.Max(0m, FinanceMoney.Normalize(Math.Max(0m, orderTotal), FinanceMoney.CanonicalCurrency));

        if (promotion == null || promotion.IsDeleted)
        {
            return BuildCalculationResult(normalizedCode, null, null, false, "کد تخفیف یافت نشد.", subtotal, 0m, 0m, null, false, 0, new());
        }

        if (!linesLoaded)
        {
            return BuildCalculationResult(promotion.Code, promotion.Id, null, false, loadError!, subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
        }

        var discount = GetPrimaryDiscount(promotion);
        var baseError = GetBaseApplicabilityMessage(promotion);
        if (baseError != null)
        {
            return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, baseError, subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
        }

        // Per-user usage limit via PromotionRedemption
        if (promotion.PerUserMaxUsage.HasValue)
        {
            if (string.IsNullOrWhiteSpace(userId))
            {
                return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, "برای استفاده از این کد تخفیف باید وارد حساب کاربری خود شوید.", subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
            }

            var userCount = await _unitOfWork.Promotions.CountUserRedemptionsAsync(promotion.Id, userId, cancellationToken);
            if (userCount >= promotion.PerUserMaxUsage.Value)
            {
                return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, "شما به سقف مجاز استفاده از این کد تخفیف رسیده‌اید.", subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
            }
        }

        // Channel match
        if (promotion.Channel != PromotionChannel.All)
        {
            if (!channel.HasValue || channel.Value == PromotionChannel.All || channel.Value != promotion.Channel)
            {
                return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, "این کد تخفیف در این کانال فروش قابل استفاده نیست.", subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
            }
        }

        // Branch restriction
        var targetBranchIds = promotion.Branches.Select(b => b.BranchId).ToHashSet(StringComparer.Ordinal);
        if (targetBranchIds.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(branchId) || !targetBranchIds.Contains(branchId.Trim()))
            {
                return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, "این کد تخفیف برای شعبه انتخاب‌شده معتبر نیست.", subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
            }
        }

        // User eligibility
        var targetUserIds = promotion.Users.Select(u => u.UserId).ToHashSet(StringComparer.Ordinal);
        if (promotion.Scope == PromotionScope.User || targetUserIds.Count > 0)
        {
            if (targetUserIds.Count == 0 || string.IsNullOrWhiteSpace(userId) || !targetUserIds.Contains(userId.Trim()))
            {
                return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, "این کد تخفیف برای حساب کاربری شما فعال نیست.", subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
            }
        }

        // Role eligibility
        var targetRoleIds = promotion.Roles.Select(r => r.RoleId).ToHashSet();
        if (promotion.Scope == PromotionScope.Role || targetRoleIds.Count > 0)
        {
            if (targetRoleIds.Count == 0 || string.IsNullOrWhiteSpace(userId))
            {
                return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, "این کد تخفیف برای نقش کاربری شما معتبر نیست.", subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
            }

            var normalizedUserId = userId.Trim();
            var userRoles = await _unitOfWork.UserRoles.GetAllAsync(ur => ur.UserId == normalizedUserId && !ur.IsDeleted);
            if (!userRoles.Any(ur => targetRoleIds.Contains(ur.RoleId)))
            {
                return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, "این کد تخفیف برای نقش کاربری شما معتبر نیست.", subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
            }
        }

        // Determine eligible lines strictly (no fallthrough to all items!)
        var (eligibleLines, eligibilityError) = await FilterEligibleLinesStrictAsync(promotion, authLines, includeSubcategories);
        if (eligibilityError != null)
        {
            return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, eligibilityError, subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
        }

        var isItemScoped = IsItemScoped(promotion);
        var eligibleSubtotal = authLines.Count > 0
            ? eligibleLines.Sum(l => l.LineSubtotal)
            : subtotal;

        if (eligibleSubtotal <= 0m)
        {
            return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, "هیچ‌یک از کالاهای سبد خرید مشمول این کد تخفیف نیستند.", subtotal, 0m, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
        }

        var minCheckBase = isItemScoped ? eligibleSubtotal : subtotal;
        var minOrderError = CheckMinimumOrder(promotion, minCheckBase);
        if (minOrderError != null)
        {
            return BuildCalculationResult(promotion.Code, promotion.Id, discount.Id, false, minOrderError, subtotal, eligibleSubtotal, 0m, promotion.MaxDiscountAmount, promotion.IsStackable, promotion.Priority, new());
        }

        var discountAmount = CalculateDiscountAmount(eligibleSubtotal, promotion, discount);
        var lines = AllocateDiscountToLines(eligibleLines, discountAmount);

        return BuildCalculationResult(
            promotion.Code,
            promotion.Id,
            discount.Id,
            true,
            "کد تخفیف با موفقیت اعمال شد.",
            subtotal,
            eligibleSubtotal,
            discountAmount,
            promotion.MaxDiscountAmount,
            promotion.IsStackable,
            promotion.Priority,
            lines);
    }

    private async Task<(bool Success, List<AuthoritativeCartLine> Lines, string? Error)> LoadAuthoritativeLinesAsync(
        List<DiscountCalculationItemDto> requestedItems)
    {
        if (requestedItems == null || requestedItems.Count == 0)
        {
            return (true, new List<AuthoritativeCartLine>(), null);
        }

        var positiveItems = requestedItems.Where(i => i.Quantity > 0m).ToList();
        if (positiveItems.Count == 0)
        {
            return (false, new List<AuthoritativeCartLine>(), "تعداد کالاهای سبد خرید نامعتبر است.");
        }

        var productIds = positiveItems.Select(i => i.ProductId).Distinct().ToList();
        var products = (await _unitOfWork.Products.GetAllAsync(q => q
                .AsNoTracking()
                .Where(p => productIds.Contains(p.Id) && !p.IsDeleted)
                .Include(p => p.Batches)))
            .ToDictionary(p => p.Id);

        Dictionary<long, decimal>? fallbackUnitPrices = null;
        var result = new List<AuthoritativeCartLine>(positiveItems.Count);

        foreach (var item in positiveItems)
        {
            if (!products.TryGetValue(item.ProductId, out var product))
            {
                return (false, new List<AuthoritativeCartLine>(), "محصول انتخاب‌شده در سیستم یافت نشد.");
            }

            var unitPrice = ProductPricingCalculator.ResolveDisplayPrice(product);
            if (unitPrice <= 0m)
            {
                if (fallbackUnitPrices == null)
                {
                    var prices = await _unitOfWork.ProductUnitPrices.GetAllAsync(q => q
                        .AsNoTracking()
                        .Where(u => productIds.Contains(u.ProductId) && !u.IsDeleted && u.Price > 0m));
                    fallbackUnitPrices = prices
                        .GroupBy(u => u.ProductId)
                        .ToDictionary(
                            g => g.Key,
                            g => g.OrderByDescending(u => u.CreatedTime).ThenByDescending(u => u.Id).First().Price);
                }

                if (!fallbackUnitPrices.TryGetValue(product.Id, out unitPrice) || unitPrice <= 0m)
                {
                    return (false, new List<AuthoritativeCartLine>(), "قیمت معتبر برای محصول در سیستم ثبت نشده است.");
                }
            }

            var normalizedUnitPrice = FinanceMoney.Normalize(unitPrice, FinanceMoney.CanonicalCurrency);
            var lineSubtotal = FinanceMoney.Normalize(item.Quantity * normalizedUnitPrice, FinanceMoney.CanonicalCurrency);

            result.Add(new AuthoritativeCartLine(
                product.Id,
                product.CategoryId,
                product.BrandId,
                item.Quantity,
                normalizedUnitPrice,
                lineSubtotal));
        }

        return (true, result, null);
    }

    private async Task<(List<AuthoritativeCartLine> EligibleLines, string? Error)> FilterEligibleLinesStrictAsync(
        Promotion promotion,
        List<AuthoritativeCartLine> lines,
        bool includeSubcategories)
    {
        var productIds = promotion.Products.Select(p => p.ProductId).ToHashSet();
        var categoryIds = promotion.Categories.Select(c => c.CategoryId).ToHashSet();
        var brandIds = promotion.Brands.Select(b => b.BrandId).ToHashSet();

        if (promotion.Scope is PromotionScope.Product or PromotionScope.Category or PromotionScope.Brand)
        {
            if (lines.Count == 0)
            {
                return (new List<AuthoritativeCartLine>(), "هیچ کالایی در سبد خرید برای بررسی شرط این کد تخفیف وجود ندارد.");
            }

            List<AuthoritativeCartLine> matched;
            switch (promotion.Scope)
            {
                case PromotionScope.Product:
                    if (productIds.Count == 0)
                        return (new List<AuthoritativeCartLine>(), "کالای هدف برای این کد تخفیف تعریف نشده است.");
                    matched = lines.Where(l => productIds.Contains(l.ProductId)).ToList();
                    break;

                case PromotionScope.Category:
                    if (categoryIds.Count == 0)
                        return (new List<AuthoritativeCartLine>(), "دسته‌بندی هدف برای این کد تخفیف تعریف نشده است.");
                    var expandedCategories = includeSubcategories
                        ? await ExpandCategoryIdsWithDescendantsAsync(categoryIds)
                        : categoryIds;
                    matched = lines.Where(l => expandedCategories.Contains(l.CategoryId)).ToList();
                    break;

                case PromotionScope.Brand:
                    if (brandIds.Count == 0)
                        return (new List<AuthoritativeCartLine>(), "برند هدف برای این کد تخفیف تعریف نشده است.");
                    matched = lines.Where(l => brandIds.Contains(l.BrandId)).ToList();
                    break;

                default:
                    matched = new List<AuthoritativeCartLine>();
                    break;
            }

            if (matched.Count == 0)
            {
                return (matched, "هیچ‌یک از کالاهای سبد خرید مشمول این کد تخفیف نیستند.");
            }

            return (matched, null);
        }

        // For All/Sitewide/Order/User/Role scopes, if item restrictions were also configured, honor them strictly.
        if (productIds.Count > 0 || categoryIds.Count > 0 || brandIds.Count > 0)
        {
            if (lines.Count == 0)
            {
                return (new List<AuthoritativeCartLine>(), "هیچ کالایی در سبد خرید برای بررسی شرط این کد تخفیف وجود ندارد.");
            }

            var expandedCategories = categoryIds.Count > 0 && includeSubcategories
                ? await ExpandCategoryIdsWithDescendantsAsync(categoryIds)
                : categoryIds;

            var matched = lines.Where(l =>
                (productIds.Count == 0 || productIds.Contains(l.ProductId))
                && (expandedCategories.Count == 0 || expandedCategories.Contains(l.CategoryId))
                && (brandIds.Count == 0 || brandIds.Contains(l.BrandId))).ToList();

            if (matched.Count == 0)
            {
                return (matched, "هیچ‌یک از کالاهای سبد خرید مشمول این کد تخفیف نیستند.");
            }

            return (matched, null);
        }

        return (lines, null);
    }

    private async Task<HashSet<int>> ExpandCategoryIdsWithDescendantsAsync(HashSet<int> seedCategoryIds)
    {
        var expanded = new HashSet<int>(seedCategoryIds);
        var allCategories = await _unitOfWork.Categories.GetAllAsync(q => q.AsNoTracking().Where(c => !c.IsDeleted));
        var childrenByParent = allCategories
            .Where(c => c.ParentId.HasValue)
            .GroupBy(c => c.ParentId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Id).ToList());

        var queue = new Queue<int>(seedCategoryIds);
        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            if (!childrenByParent.TryGetValue(currentId, out var children)) continue;
            foreach (var childId in children)
            {
                if (expanded.Add(childId))
                {
                    queue.Enqueue(childId);
                }
            }
        }

        return expanded;
    }

    private static bool IsItemScoped(Promotion promotion) =>
        promotion.Scope is PromotionScope.Product or PromotionScope.Category or PromotionScope.Brand
        || promotion.Products.Count > 0
        || promotion.Categories.Count > 0
        || promotion.Brands.Count > 0;

    private async Task<Promotion> GetPromotionOrThrowAsync(int discountId, bool asNoTracking = true)
    {
        var promotion = await _unitOfWork.Promotions.GetPromotionWithDetailsAsync(discountId, asNoTracking);
        if (promotion == null)
        {
            throw new KeyNotFoundException($"Discount with ID {discountId} was not found.");
        }

        return promotion;
    }

    private async Task PopulateScopeLabelsAsync(IReadOnlyCollection<PromotionDiscountDto> dtos)
    {
        if (dtos.Count == 0)
        {
            return;
        }

        var categoryIds = dtos.SelectMany(d => d.CategoryIds).Distinct().ToList();
        var brandIds = dtos.SelectMany(d => d.BrandIds).Distinct().ToList();
        var productIds = dtos.SelectMany(d => d.ProductIds).Distinct().ToList();
        var userIds = dtos.SelectMany(d => d.UserIds).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        var roleIds = dtos.SelectMany(d => d.RoleIds).Distinct().ToList();

        var categoryLabels = categoryIds.Count == 0
            ? new Dictionary<int, string>()
            : await _unitOfWork.Categories
                .GetAll(c => categoryIds.Contains(c.Id) && !c.IsDeleted)
                .AsNoTracking()
                .Select(c => new { c.Id, c.Name })
                .ToDictionaryAsync(c => c.Id, c => c.Name ?? $"Category #{c.Id}");

        var brandLabels = brandIds.Count == 0
            ? new Dictionary<int, string>()
            : await _unitOfWork.Brands
                .GetAll(b => brandIds.Contains(b.Id) && !b.IsDeleted)
                .AsNoTracking()
                .Select(b => new { b.Id, b.Name })
                .ToDictionaryAsync(b => b.Id, b => b.Name ?? $"Brand #{b.Id}");

        var productLabels = productIds.Count == 0
            ? new Dictionary<long, string>()
            : await _unitOfWork.Products
                .GetAll(p => productIds.Contains(p.Id) && !p.IsDeleted)
                .AsNoTracking()
                .Select(p => new { p.Id, p.Name })
                .ToDictionaryAsync(p => p.Id, p => p.Name ?? $"Product #{p.Id}");

        var userLabels = userIds.Count == 0
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : (await _unitOfWork.Users
                .GetAll(u => userIds.Contains(u.Id) && !u.IsDeleted)
                .AsNoTracking()
                .Select(u => new { u.Id, u.FirstName, u.LastName, u.Username, u.PhoneNumber })
                .ToListAsync())
                .ToDictionary(
                    u => u.Id,
                    u =>
                    {
                        var fullName = $"{u.FirstName} {u.LastName}".Trim();
                        if (!string.IsNullOrWhiteSpace(fullName))
                            return string.IsNullOrWhiteSpace(u.PhoneNumber) ? fullName : $"{fullName} ({u.PhoneNumber})";
                        return !string.IsNullOrWhiteSpace(u.Username) ? u.Username : (u.PhoneNumber ?? u.Id);
                    },
                    StringComparer.Ordinal);

        var roleLabels = roleIds.Count == 0
            ? new Dictionary<int, string>()
            : await _unitOfWork.Roles
                .GetAll(r => roleIds.Contains(r.Id) && !r.IsDeleted)
                .AsNoTracking()
                .Select(r => new { r.Id, r.Name })
                .ToDictionaryAsync(r => r.Id, r => r.Name ?? $"Role #{r.Id}");

        foreach (var dto in dtos)
        {
            dto.ScopeLabels = new DiscountScopeLabelsDto
            {
                Categories = dto.CategoryIds
                    .Select(id => new ScopeLabelItemDto { Id = id.ToString(), Label = categoryLabels.TryGetValue(id, out var label) ? label : $"#{id}" })
                    .ToList(),
                Brands = dto.BrandIds
                    .Select(id => new ScopeLabelItemDto { Id = id.ToString(), Label = brandLabels.TryGetValue(id, out var label) ? label : $"#{id}" })
                    .ToList(),
                Products = dto.ProductIds
                    .Select(id => new ScopeLabelItemDto { Id = id.ToString(), Label = productLabels.TryGetValue(id, out var label) ? label : $"#{id}" })
                    .ToList(),
                Users = dto.UserIds
                    .Select(id => new ScopeLabelItemDto { Id = id, Label = userLabels.TryGetValue(id, out var label) ? label : id })
                    .ToList(),
                Roles = dto.RoleIds
                    .Select(id => new ScopeLabelItemDto { Id = id.ToString(), Label = roleLabels.TryGetValue(id, out var label) ? label : $"#{id}" })
                    .ToList()
            };
        }
    }

    private static PromotionDiscountDto ToDiscountDto(Promotion promotion)
    {
        var discount = GetPrimaryDiscount(promotion);
        var minimumOrder = GetMinimumOrder(promotion);
        var status = GetStatus(promotion, discount);

        var productIds = promotion.Products.Select(p => p.ProductId).Distinct().ToList();
        var categoryIds = promotion.Categories.Select(c => c.CategoryId).Distinct().ToList();
        var brandIds = promotion.Brands.Select(b => b.BrandId).Distinct().ToList();
        var userIds = promotion.Users.Select(u => u.UserId).Distinct().ToList();
        var roleIds = promotion.Roles.Select(r => r.RoleId).Distinct().ToList();
        var branchIds = promotion.Branches.Select(b => b.BranchId).Distinct().ToList();

        return new PromotionDiscountDto
        {
            Id = promotion.Id,
            Code = promotion.Code,
            DiscountType = ToClientDiscountType(discount.Type),
            Amount = discount.Value,
            MaxDiscountAmount = promotion.MaxDiscountAmount,
            StartDate = promotion.StartDate,
            EndDate = promotion.EndDate,
            MinimumOrder = minimumOrder,
            MaxUsage = discount.MaxUsage,
            PerUserMaxUsage = promotion.PerUserMaxUsage,
            UsedCount = discount.UsedCount,
            Description = promotion.Description,
            IsActive = promotion.IsEnabled,
            Status = status,
            Channel = ToClientChannel(promotion.Channel),
            IsStackable = promotion.IsStackable,
            Priority = promotion.Priority,
            Scope = new DiscountScopeDto
            {
                Type = ToClientScope(promotion.Scope),
                ProductIds = productIds,
                CategoryIds = categoryIds,
                BrandIds = brandIds,
                UserIds = userIds,
                RoleIds = roleIds,
                BranchIds = branchIds,
                IncludeSubcategories = true
            },
            ProductIds = productIds,
            CategoryIds = categoryIds,
            BrandIds = brandIds,
            UserIds = userIds,
            RoleIds = roleIds,
            BranchIds = branchIds,
            CreatedAt = promotion.CreatedTime,
            UpdatedAt = promotion.ModifiedTime
        };
    }

    private static Discount GetPrimaryDiscount(Promotion promotion) =>
        promotion.Discounts?.FirstOrDefault() ?? throw new InvalidOperationException("Promotion does not contain a discount definition.");

    private static DiscountScopeDto MergeScope(
        DiscountScopeDto? scopeDto,
        List<long>? flatProductIds,
        List<int>? flatCategoryIds,
        List<int>? flatBrandIds,
        List<string>? flatUserIds,
        List<int>? flatRoleIds,
        List<string>? flatBranchIds,
        string fallbackType = "all")
    {
        var type = !string.IsNullOrWhiteSpace(scopeDto?.Type) ? scopeDto!.Type : fallbackType;

        var productIds = scopeDto?.ProductIds?.Count > 0 ? scopeDto.ProductIds : (flatProductIds ?? new List<long>());
        var categoryIds = scopeDto?.CategoryIds?.Count > 0 ? scopeDto.CategoryIds : (flatCategoryIds ?? new List<int>());
        var brandIds = scopeDto?.BrandIds?.Count > 0 ? scopeDto.BrandIds : (flatBrandIds ?? new List<int>());
        var userIds = scopeDto?.UserIds?.Count > 0 ? scopeDto.UserIds : (flatUserIds ?? new List<string>());
        var roleIds = scopeDto?.RoleIds?.Count > 0 ? scopeDto.RoleIds : (flatRoleIds ?? new List<int>());
        var branchIds = scopeDto?.BranchIds?.Count > 0 ? scopeDto.BranchIds : (flatBranchIds ?? new List<string>());

        if (string.IsNullOrWhiteSpace(scopeDto?.Type))
        {
            if (productIds.Count > 0) type = "products";
            else if (categoryIds.Count > 0) type = "categories";
            else if (brandIds.Count > 0) type = "brands";
            else if (userIds.Count > 0) type = "users";
            else if (roleIds.Count > 0) type = "roles";
        }

        return new DiscountScopeDto
        {
            Type = type,
            ProductIds = productIds,
            CategoryIds = categoryIds,
            BrandIds = brandIds,
            UserIds = userIds,
            RoleIds = roleIds,
            BranchIds = branchIds,
            IncludeSubcategories = scopeDto?.IncludeSubcategories ?? true
        };
    }

    private static void ValidateCreateRequest(CreateDiscountRequestDto request)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        if (string.IsNullOrWhiteSpace(request.Code)) throw new ArgumentException("Discount code is required.");
        if (request.StartDate == default) throw new ArgumentException("Start date is required.");
        if (request.EndDate == default) throw new ArgumentException("End date is required.");
        if (request.EndDate < request.StartDate) throw new ArgumentException("End date must be on or after start date.");
        if (request.MaxUsage.HasValue && request.MaxUsage.Value <= 0) throw new ArgumentException("Max usage must be greater than zero.");
        if (request.PerUserMaxUsage.HasValue && request.PerUserMaxUsage.Value <= 0) throw new ArgumentException("Per-user max usage must be greater than zero.");
        if (request.MinimumOrder.HasValue && request.MinimumOrder.Value < 0) throw new ArgumentException("Minimum order cannot be negative.");
        if (request.MaxDiscountAmount.HasValue && request.MaxDiscountAmount.Value <= 0) throw new ArgumentException("Max discount amount must be greater than zero.");
        ValidateAmount(request.Amount, ParseDiscountType(request.DiscountType));
    }

    private static void ValidateAmount(decimal amount, DiscountType type)
    {
        if (amount <= 0) throw new ArgumentException("Discount amount must be greater than zero.");
        if (type == DiscountType.Percentage && amount > 100) throw new ArgumentException("Percentage discounts cannot be greater than 100.");
    }

    private static decimal? NormalizeOptionalPositive(decimal? value, string fieldName)
    {
        if (!value.HasValue) return null;
        if (value.Value <= 0m) throw new ArgumentException($"{fieldName} must be greater than zero.");
        return FinanceMoney.Normalize(value.Value, FinanceMoney.CanonicalCurrency);
    }

    private static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();

    private static DateTime NormalizeDate(DateTime date) => date.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(date, DateTimeKind.Utc)
        : date.ToUniversalTime();

    private static DiscountType ParseDiscountType(string discountType) =>
        discountType?.Trim().ToLowerInvariant() switch
        {
            "percentage" or "percent" => DiscountType.Percentage,
            "fixed" or "fixedamount" or "fixed_amount" => DiscountType.FixedAmount,
            _ => throw new ArgumentException("Discount type must be 'percentage' or 'fixed'.")
        };

    private static PromotionScope ParseScope(string? scope) =>
        scope?.Trim().ToLowerInvariant() switch
        {
            null or "" or "all" or "general" or "sitewide" => PromotionScope.All,
            "order" or "orders" => PromotionScope.Order,
            "product" or "products" => PromotionScope.Product,
            "category" or "categories" => PromotionScope.Category,
            "brand" or "brands" => PromotionScope.Brand,
            "user" or "users" => PromotionScope.User,
            "role" or "roles" => PromotionScope.Role,
            _ => throw new ArgumentException("Scope type must be all, order, products, categories, brands, users, or roles.")
        };

    private static PromotionChannel ParseChannel(string? channel) =>
        channel?.Trim().Replace("-", "_").ToLowerInvariant() switch
        {
            null or "" or "all" => PromotionChannel.All,
            "online" or "storefront" => PromotionChannel.Online,
            "physicalpos" or "physical_pos" or "pos" => PromotionChannel.PhysicalPos,
            _ => throw new ArgumentException("Channel must be all, online, or physical_pos.")
        };

    private static PromotionChannel? ParseOptionalChannel(string? channel)
    {
        if (string.IsNullOrWhiteSpace(channel)) return null;
        return ParseChannel(channel);
    }

    private static PromotionChannel MapOrderChannel(OrderChannel channel) => channel switch
    {
        OrderChannel.PhysicalPos => PromotionChannel.PhysicalPos,
        OrderChannel.Online => PromotionChannel.Online,
        _ => PromotionChannel.All
    };

    private static string ToClientDiscountType(DiscountType type) => type == DiscountType.Percentage ? "percentage" : "fixed";

    private static string ToClientScope(PromotionScope scope) => scope switch
    {
        PromotionScope.All or PromotionScope.Sitewide => "all",
        PromotionScope.Order => "order",
        PromotionScope.Product => "products",
        PromotionScope.Category => "categories",
        PromotionScope.Brand => "brands",
        PromotionScope.User => "users",
        PromotionScope.Role => "roles",
        _ => "all"
    };

    private static string ToClientChannel(PromotionChannel channel) => channel switch
    {
        PromotionChannel.Online => "online",
        PromotionChannel.PhysicalPos => "physical_pos",
        _ => "all"
    };

    private static string GetStatus(Promotion promotion, Discount discount)
    {
        if (!promotion.IsEnabled) return "inactive";
        if (promotion.EndDate < DateTime.UtcNow) return "expired";
        if (discount.MaxUsage.HasValue && discount.UsedCount >= discount.MaxUsage.Value) return "used";
        return "active";
    }

    private static decimal? GetMinimumOrder(Promotion promotion)
    {
        var condition = promotion.Conditions?.FirstOrDefault(c => c.Type == ConditionType.MinOrderAmount);
        return decimal.TryParse(condition?.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var minimumOrder) ? minimumOrder : null;
    }

    private static void SetMinimumOrderCondition(Promotion promotion, decimal? minimumOrder)
    {
        if (minimumOrder.HasValue && minimumOrder.Value < 0) throw new ArgumentException("Minimum order cannot be negative.");

        var existing = promotion.Conditions.FirstOrDefault(c => c.Type == ConditionType.MinOrderAmount);
        if (!minimumOrder.HasValue)
        {
            if (existing != null) promotion.Conditions.Remove(existing);
            return;
        }

        if (existing == null)
        {
            promotion.Conditions.Add(new PromotionCondition
            {
                Type = ConditionType.MinOrderAmount,
                Value = minimumOrder.Value.ToString(CultureInfo.InvariantCulture)
            });
            return;
        }

        existing.Value = minimumOrder.Value.ToString(CultureInfo.InvariantCulture);
    }

    private static void ApplyTargetMappings(
        Promotion promotion,
        List<long>? productIds,
        List<int>? categoryIds,
        List<int>? brandIds,
        List<string>? userIds,
        List<int>? roleIds,
        List<string>? branchIds)
    {
        if (productIds != null)
        {
            promotion.Products.Clear();
            foreach (var productId in productIds.Distinct())
            {
                promotion.Products.Add(new ProductPromotion { ProductId = productId });
            }
        }

        if (categoryIds != null)
        {
            promotion.Categories.Clear();
            foreach (var categoryId in categoryIds.Distinct())
            {
                promotion.Categories.Add(new CategoryPromotion { CategoryId = categoryId });
            }
        }

        if (brandIds != null)
        {
            promotion.Brands.Clear();
            foreach (var brandId in brandIds.Distinct())
            {
                promotion.Brands.Add(new BrandPromotion { BrandId = brandId });
            }
        }

        if (userIds != null)
        {
            promotion.Users.Clear();
            foreach (var userId in userIds.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()).Distinct(StringComparer.Ordinal))
            {
                promotion.Users.Add(new UserPromotion { UserId = userId });
            }
        }

        if (roleIds != null)
        {
            promotion.Roles.Clear();
            foreach (var roleId in roleIds.Distinct())
            {
                promotion.Roles.Add(new RolePromotion { RoleId = roleId });
            }
        }

        if (branchIds != null)
        {
            promotion.Branches.Clear();
            foreach (var branchId in branchIds.Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b.Trim()).Distinct(StringComparer.Ordinal))
            {
                promotion.Branches.Add(new BranchPromotion { BranchId = branchId });
            }
        }
    }

    private static string? GetBaseApplicabilityMessage(Promotion promotion)
    {
        var discount = GetPrimaryDiscount(promotion);
        var now = DateTime.UtcNow;
        if (!promotion.IsEnabled) return "کد تخفیف غیرفعال است.";
        if (promotion.StartDate > now) return "زمان استفاده از این کد تخفیف هنوز فرا نرسیده است.";
        if (promotion.EndDate < now) return "مهلت استفاده از این کد تخفیف به پایان رسیده است.";
        if (discount.MaxUsage.HasValue && discount.UsedCount >= discount.MaxUsage.Value) return "ظرفیت استفاده از این کد تخفیف به پایان رسیده است.";
        return null;
    }

    private static string? CheckMinimumOrder(Promotion promotion, decimal baseAmount)
    {
        var minimumOrder = GetMinimumOrder(promotion);
        if (minimumOrder.HasValue && baseAmount < minimumOrder.Value)
        {
            return $"حداقل مبلغ خرید برای استفاده از این کد تخفیف {minimumOrder.Value:N0} ریال است.";
        }

        return null;
    }

    private static decimal CalculateDiscountAmount(decimal eligibleSubtotal, Promotion promotion, Discount discount)
    {
        var raw = discount.Type == DiscountType.Percentage
            ? eligibleSubtotal * (discount.Value / 100m)
            : discount.Value;

        if (discount.Type == DiscountType.Percentage && promotion.MaxDiscountAmount.HasValue)
        {
            raw = Math.Min(raw, promotion.MaxDiscountAmount.Value);
        }

        return FinanceMoney.Normalize(Math.Min(eligibleSubtotal, Math.Max(0m, raw)), FinanceMoney.CanonicalCurrency);
    }

    private static List<DiscountCalculationLineDto> AllocateDiscountToLines(List<AuthoritativeCartLine> eligibleLines, decimal discountAmount)
    {
        if (eligibleLines.Count == 0 || discountAmount <= 0m) return new List<DiscountCalculationLineDto>();

        var subtotal = eligibleLines.Sum(i => i.LineSubtotal);
        if (subtotal <= 0m) return new List<DiscountCalculationLineDto>();

        var allocatedSoFar = 0m;
        var result = new List<DiscountCalculationLineDto>(eligibleLines.Count);

        for (var i = 0; i < eligibleLines.Count; i++)
        {
            var item = eligibleLines[i];
            decimal lineDiscount;
            if (i == eligibleLines.Count - 1)
            {
                lineDiscount = Math.Max(0m, Math.Min(item.LineSubtotal, discountAmount - allocatedSoFar));
            }
            else
            {
                lineDiscount = FinanceMoney.Normalize(discountAmount * (item.LineSubtotal / subtotal), FinanceMoney.CanonicalCurrency);
                var remaining = Math.Max(0m, discountAmount - allocatedSoFar);
                if (lineDiscount > remaining) lineDiscount = remaining;
                if (lineDiscount > item.LineSubtotal) lineDiscount = item.LineSubtotal;
            }

            allocatedSoFar += lineDiscount;
            var finalLineTotal = Math.Max(0m, item.LineSubtotal - lineDiscount);
            var discountedUnitPrice = item.Quantity > 0m
                ? Math.Round(finalLineTotal / item.Quantity, 2, MidpointRounding.AwayFromZero)
                : 0m;

            result.Add(new DiscountCalculationLineDto
            {
                ProductId = item.ProductId,
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
                LineSubtotal = item.LineSubtotal,
                DiscountAmount = lineDiscount,
                DiscountedUnitPrice = discountedUnitPrice,
                FinalLineTotal = finalLineTotal
            });
        }

        return result;
    }

    private static DiscountCalculationResultDto BuildCalculationResult(
        string code,
        int? promotionId,
        int? discountId,
        bool isApplicable,
        string message,
        decimal subtotal,
        decimal eligibleSubtotal,
        decimal discountAmount,
        decimal? maxDiscountAmount,
        bool isStackable,
        int priority,
        List<DiscountCalculationLineDto> lines)
    {
        return new DiscountCalculationResultDto
        {
            PromotionId = promotionId,
            DiscountId = discountId,
            Code = code,
            IsApplicable = isApplicable,
            Message = message,
            Subtotal = subtotal,
            EligibleSubtotal = eligibleSubtotal,
            DiscountAmount = discountAmount,
            MaxDiscountAmount = maxDiscountAmount,
            IsStackable = isStackable,
            Priority = priority,
            FinalTotal = Math.Max(0m, subtotal - discountAmount),
            Lines = lines
        };
    }

    private static bool CheckConditions(object entity, ICollection<PromotionCondition> conditions)
    {
        foreach (var condition in conditions)
        {
            if (condition.Type == ConditionType.DateRange)
            {
                var dateRange = condition.Value.Split(" to ");
                if (dateRange.Length == 2
                    && DateTime.TryParse(dateRange[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var start)
                    && DateTime.TryParse(dateRange[1], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end))
                {
                    if (DateTime.UtcNow < start || DateTime.UtcNow > end) return false;
                }
            }
            if (entity is Order order && condition.Type == ConditionType.MinOrderAmount)
            {
                if (decimal.TryParse(condition.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var minAmount)
                    && GetOrderSubtotal(order) < minAmount)
                {
                    return false;
                }
            }
            else if (entity is Product product)
            {
                if (condition.Type == ConditionType.ProductId && long.TryParse(condition.Value, out var productId) && product.Id != productId) return false;
                if (condition.Type == ConditionType.CategoryId && int.TryParse(condition.Value, out var categoryId) && product.CategoryId != categoryId) return false;
                if (condition.Type == ConditionType.BrandId && int.TryParse(condition.Value, out var brandId) && product.BrandId != brandId) return false;
            }
        }
        return true;
    }

    private static decimal GetOrderSubtotal(Order order) => order.Items.Sum(item => item.Quantity * item.UnitPrice);

    private sealed record AuthoritativeCartLine(
        long ProductId,
        int CategoryId,
        int BrandId,
        decimal Quantity,
        decimal UnitPrice,
        decimal LineSubtotal);
}
