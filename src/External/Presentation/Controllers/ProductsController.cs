
using Application.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Presentation.Helpers;

namespace Presentation.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ProductController : ControllerBase
{
    private const string ProductImageSubFolder = "images/products";
    private const long MaxUploadSizeBytes = 10 * 1024 * 1024;
    private const string CreateProductIdempotencyScope = "product:create";

    private readonly IProductService _productService;
    private readonly ProductAttributeService _attributeService;
    private readonly ProductDimensionsService _dimensionsService;
    private readonly ProductReviewService _reviewService;
    private readonly ProductStockService _stockService;
    private readonly ProductVariantService _variantService;
    private readonly ProductImageService _imageService;
    private readonly ProductSupplierService _supplierService;
    private readonly ProductTagService _tagService;
    private readonly ProductUnitPriceService _unitPriceService;
    private readonly IImageHelper _imageHelper;
    private readonly IHomeCacheService _homeCacheService;

    public ProductController(
        IProductService productService,
        ProductAttributeService attributeService,
        ProductDimensionsService dimensionsService,
        ProductReviewService reviewService,
        ProductStockService stockService,
        ProductVariantService variantService,
        ProductImageService imageService,
        ProductSupplierService supplierService,
        ProductTagService tagService,
        ProductUnitPriceService unitPriceService,
        IImageHelper imageHelper,
        IHomeCacheService homeCacheService)
    {
        _productService = productService;
        _attributeService = attributeService;
        _dimensionsService = dimensionsService;
        _reviewService = reviewService;
        _stockService = stockService;
        _variantService = variantService;
        _imageService = imageService;
        _supplierService = supplierService;
        _tagService = tagService;
        _unitPriceService = unitPriceService;
        _imageHelper = imageHelper;
        _homeCacheService = homeCacheService;
    }

    // Product CRUD Operations
    [Authorize]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    [EnableRateLimiting("ProductUrlImportPolicy")]
    [HttpPost("import-from-url")]
    [HttpPost("/api/products/import-from-url")]
    public async Task<IActionResult> ImportFromUrl(
        [FromBody] ImportProductFromUrlRequestDto? request,
        [FromServices] IProductUrlImportService importService,
        [FromServices] IUserService userService,
        [FromServices] ICurrentUserService? currentUserService = null,
        CancellationToken cancellationToken = default)
    {
        var denied = await PermissionAuthorizationHelper.RequirePermissionAsync(
            this,
            userService,
            currentUserService,
            PermissionCatalog.CatalogProductsWrite);
        if (denied != null)
            return denied;

        if (request == null || string.IsNullOrWhiteSpace(request.Url))
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = "آدرس لینک محصول الزامی است.",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }

        try
        {
            var imported = await importService.ImportFromUrlAsync(request, cancellationToken);
            return Ok(ApiResponse<ImportProductFromUrlResponseDto>.Ok(
                imported,
                "اطلاعات محصول با موفقیت واکشی شد.",
                HttpContext?.TraceIdentifier ?? string.Empty));
        }
        catch (SsrfValidationException ex)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = ex.Message,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ErrorCode = ErrorCodes.BadRequest,
                Message = ex.Message,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty
            });
        }
        catch (ProductUrlImportException ex)
        {
            var (statusCode, errorCode) = MapUpstreamStatus(ex.StatusCode, ex.IsTimeout);

            return StatusCode(statusCode, new ApiErrorResponse
            {
                StatusCode = statusCode,
                ErrorCode = errorCode,
                Message = ex.Message,
                Details = ex.DiagnosticDetails ?? (ex.StatusCode.HasValue
                    ? $"UpstreamStatus={(int)ex.StatusCode.Value} ({ex.StatusCode.Value})"
                    : null),
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty,
                UpstreamHost = ex.UpstreamHost,
                UpstreamStatusCode = ex.UpstreamStatusCode,
                AttemptedStrategies = ex.AttemptedStrategies,
                CanUseManualFallback = ex.CanUseManualFallback
            });
        }
        catch (HttpRequestException ex)
        {
            var (statusCode, errorCode) = MapUpstreamStatus(ex.StatusCode, isTimeout: false);

            return StatusCode(statusCode, new ApiErrorResponse
            {
                StatusCode = statusCode,
                ErrorCode = errorCode,
                Message = ex.Message,
                Details = ex.StatusCode.HasValue
                    ? $"UpstreamStatus={(int)ex.StatusCode.Value} ({ex.StatusCode.Value})"
                    : null,
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty,
                UpstreamStatusCode = ex.StatusCode.HasValue ? (int)ex.StatusCode.Value : null,
                CanUseManualFallback = true
            });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new ApiErrorResponse
            {
                StatusCode = StatusCodes.Status504GatewayTimeout,
                ErrorCode = ErrorCodes.DependencyFailure,
                Message = "درخواست واکشی اطلاعات محصول از سایت مقصد با وقفه زمانی (Timeout) مواجه شد.",
                TraceId = HttpContext?.TraceIdentifier ?? string.Empty,
                Path = HttpContext?.Request.Path.ToString() ?? string.Empty,
                UpstreamStatusCode = StatusCodes.Status504GatewayTimeout,
                CanUseManualFallback = true
            });
        }
    }

    private static (int StatusCode, string ErrorCode) MapUpstreamStatus(HttpStatusCode? upstreamStatus, bool isTimeout)
    {
        if (isTimeout || upstreamStatus == HttpStatusCode.GatewayTimeout)
            return (StatusCodes.Status504GatewayTimeout, ErrorCodes.DependencyFailure);

        return upstreamStatus switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.Gone => (StatusCodes.Status404NotFound, ErrorCodes.NotFound),
            HttpStatusCode.TooManyRequests => (StatusCodes.Status429TooManyRequests, ErrorCodes.DependencyFailure),
            HttpStatusCode.BadRequest => (StatusCodes.Status400BadRequest, ErrorCodes.BadRequest),
            _ => (StatusCodes.Status502BadGateway, ErrorCodes.DependencyFailure)
        };
    }

    [AllowAnonymous]
    [HttpGet("products")]
    public async Task<IActionResult> GetAllProducts([FromQuery] ProductCatalogQueryParams? query = null)
    {
        if (query is { HasQueryParameters: true })
        {
            var pagedProducts = await _productService.GetProductCardsPagedSlimAsync(query);
            SanitizeSummaryCards(pagedProducts.Items);
            return Ok(pagedProducts);
        }

        var products = await _productService.GetAllProductCardsSlimAsync();
        SanitizeSummaryCards(products);
        return Ok(products);
    }

    private static void SanitizeSummaryCards(IReadOnlyList<ProductCardDto>? cards)
    {
        if (cards is null)
        {
            return;
        }

        foreach (var card in cards)
        {
            card.ContentBlocks = null;
            card.ThumbnailUrl ??= card.CoverImage;
        }
    }

    [AllowAnonymous]
    [HttpGet("products/{id}")]
    public async Task<IActionResult> GetProductById(int id)
    {
        var product = await _productService.GetProductByIdAsync(id);
        return Ok(product);
    }

    [AllowAnonymous]
    [HttpGet("products/{id}/detail")]
    public async Task<IActionResult> GetProductDetailById(int id)
    {
        var product = await _productService.GetProductDetailByIdAsync(id);
        return HttpCachingHelper.OkWithPublicCacheOrNotModified(this, product);
    }

    [Authorize]
    [PrivateNoStore]
    [RequirePermission(
        PermissionCatalog.CatalogProductsRead,
        PermissionCatalog.CatalogProductsWrite,
        PermissionCatalog.CatalogProductsUpdate)]
    [HttpGet("products/{id}/admin-detail")]
    public async Task<IActionResult> GetProductAdminDetailById(int id)
    {
        var product = await _productService.GetProductAdminDetailByIdAsync(id);
        return Ok(product);
    }

    [HttpPost("products")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> CreateProduct(
        CreateProductRequest dto,
        [FromServices] IMemoryCache memoryCache,
        [FromServices] IRedisCacheService? redisCache = null,
        CancellationToken cancellationToken = default)
    {
        var idempotencyKey = Request?.Headers["Idempotency-Key"].FirstOrDefault()?.Trim();
        var userId = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? User?.FindFirst("sub")?.Value;

        var created = await IdempotencyHelper.ExecuteAsync(
            CreateProductIdempotencyScope,
            userId,
            idempotencyKey,
            () => CreateProductCoreAsync(dto),
            memoryCache,
            redisCache,
            cancellationToken: cancellationToken);

        return CreatedAtAction(nameof(GetProductById), new { id = created.Id }, created);
    }

    private async Task<ProductDto> CreateProductCoreAsync(CreateProductRequest dto)
    {
        var product = await _productService.AddProductAsync(dto);
        _homeCacheService.Invalidate();
        return await _productService.GetProductDetailByIdAsync(product.Id);
    }

    [HttpPut("products/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateProduct(int id, UpdateProductRequest productDto)
    {
        var updated = await _productService.UpdateProductAsync(id, productDto);
        _homeCacheService.Invalidate();
        return Ok(updated);
    }

    [HttpDelete("products/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteProduct(int id)
    {
        await _productService.DeleteProductAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }


    [AllowAnonymous]
    [HttpGet("products/{id:int}/attribute-values")]
    public async Task<IActionResult> GetProductAttributeValues(long id)
    {
        var values = await _productService.GetProductAttributeValuesAsync(id);
        return Ok(values);
    }

    [HttpPut("products/{id:int}/attribute-values")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> SaveProductAttributeValues(long id, List<ProductAttributeValueDto> values)
    {
        await _productService.SaveProductAttributeValuesAsync(id, values);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("products/{id:long}/content-blocks")]
    public async Task<IActionResult> GetProductContentBlocks(long id)
    {
        var blocks = await _productService.GetProductContentBlocksAsync(id);
        return Ok(blocks);
    }

    [HttpPut("products/{id:long}/content-blocks")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> SaveProductContentBlocks(long id, [FromBody] List<ProductContentBlockDto> contentBlocks)
    {
        var saved = await _productService.SaveProductContentBlocksAsync(id, contentBlocks);
        _homeCacheService.Invalidate();
        return Ok(saved);
    }

    [HttpPatch("products/{id:long}/pricing-strategy")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdatePricingStrategy(long id, [FromBody] UpdateProductPricingStrategyRequest request)
    {
        var updated = await _productService.UpdatePricingStrategyAsync(id, request.PricingStrategy);
        _homeCacheService.Invalidate();
        return Ok(updated);
    }

    // Product Search Operations
    [AllowAnonymous]
    [HttpGet("global-search")]
    [HttpGet("/api/products/global-search")]
    public async Task<ActionResult<GlobalSearchResponseDto>> GlobalSearch(
        [FromQuery(Name = "q")] string? q = null,
        [FromQuery] int limit = 8,
        CancellationToken cancellationToken = default)
    {
        var result = await _productService.GlobalSearchAsync(q, limit, cancellationToken);
        return (ActionResult)HttpCachingHelper.OkWithPublicCacheOrNotModified(this, result);
    }

    [AllowAnonymous]
    [HttpGet("products/search")]
    public async Task<ActionResult<PagedResultDto<ProductCardDto>>> SearchProducts([FromQuery] ProductCatalogQueryParams query)
    {
        var result = await _productService.GetProductCardsPagedAsync(query);
        return Ok(result);
    }

    [AllowAnonymous]
    [HttpGet("products/search/name")]
    public async Task<IActionResult> SearchProductsByName(string name, [FromQuery] int page = 1, [FromQuery] int pageSize = 24)
    {
        var products = await _productService.SearchProductsByNameAsync(name, page, pageSize);
        return Ok(products);
    }

    [AllowAnonymous]
    [HttpGet("products/search/price")]
    public async Task<IActionResult> SearchProductsByPriceRange(decimal minPrice, decimal maxPrice, [FromQuery] int page = 1, [FromQuery] int pageSize = 24)
    {
        var products = await _productService.SearchProductsByPriceRangeAsync(minPrice, maxPrice, page, pageSize);
        return Ok(products);
    }

    [AllowAnonymous]
    [HttpGet("products/search/category")]
    public async Task<IActionResult> SearchProductsByCategory(int categoryId, [FromQuery] int page = 1, [FromQuery] int pageSize = 24)
    {
        var products = await _productService.SearchProductsByCategoryAsync(categoryId, page, pageSize);
        return Ok(products);
    }

    // ProductAttribute CRUD Operations
    [AllowAnonymous]
    [HttpGet("attributes")]
    public async Task<IActionResult> GetAllAttributes()
    {
        var attributes = await _attributeService.GetAllAttributesAsync();
        return Ok(attributes);
    }

    [AllowAnonymous]
    [HttpGet("attributes/{id}")]
    public async Task<IActionResult> GetAttributeById(int id)
    {
        var attribute = await _attributeService.GetAttributeByIdAsync(id);
        return Ok(attribute);
    }

    [HttpPost("attributes")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> AddAttribute(ProductAttributeDto attributeDto)
    {
        await _attributeService.AddAttributeAsync(attributeDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetAttributeById), new { id = attributeDto.Id }, attributeDto);
    }

    [HttpPut("attributes/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateAttribute(int id, ProductAttributeDto attributeDto)
    {
        if (id != attributeDto.Id) return BadRequest();
        await _attributeService.UpdateAttributeAsync(attributeDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("attributes/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteAttribute(int id)
    {
        await _attributeService.DeleteAttributeAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    // ProductAttribute Search Operations
    [AllowAnonymous]
    [HttpGet("attributes/search/product")]
    public async Task<IActionResult> SearchAttributesByProductId(int productId)
    {
        var attributes = await _attributeService.SearchAttributesByProductIdAsync(productId);
        return Ok(attributes);
    }

    [AllowAnonymous]
    [HttpGet("attributes/search/key")]
    public async Task<IActionResult> SearchAttributesByKey(string key)
    {
        var attributes = await _attributeService.SearchAttributesByKeyAsync(key);
        return Ok(attributes);
    }

    // ProductDimensions CRUD Operations
    [AllowAnonymous]
    [HttpGet("dimensions/{id}")]
    public async Task<IActionResult> GetDimensionsById(int id)
    {
        var dimensions = await _dimensionsService.GetDimensionsByIdAsync(id);
        return Ok(dimensions);
    }

    [HttpPost("dimensions")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> AddDimensions(ProductDimensionsDto dimensionsDto)
    {
        await _dimensionsService.AddDimensionsAsync(dimensionsDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetDimensionsById), new { id = dimensionsDto.Id }, dimensionsDto);
    }

    [HttpPut("dimensions/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateDimensions(int id, ProductDimensionsDto dimensionsDto)
    {
        if (id != dimensionsDto.Id) return BadRequest();
        await _dimensionsService.UpdateDimensionsAsync(dimensionsDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("dimensions/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteDimensions(int id)
    {
        await _dimensionsService.DeleteDimensionsAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    // ProductDimensions Search Operation
    [AllowAnonymous]
    [HttpGet("dimensions/search/product")]
    public async Task<IActionResult> SearchDimensionsByProductId(int productId)
    {
        var dimensions = await _dimensionsService.SearchDimensionsByProductIdAsync(productId);
        return Ok(dimensions);
    }

    // ProductReview Moderation & Storefront Operations
    [AllowAnonymous]
    [HttpGet("{productId:long}/reviews")]
    [HttpGet("/api/products/{productId:long}/reviews")]
    public async Task<IActionResult> GetApprovedProductReviews(
        long productId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var result = await _reviewService.GetApprovedReviewsPagedAsync(productId, page, pageSize, cancellationToken);
        return Ok(result);
    }

    [Authorize]
    [HttpPost("{productId:long}/reviews")]
    [HttpPost("/api/products/{productId:long}/reviews")]
    public async Task<IActionResult> SubmitCustomerReviewForProduct(
        long productId,
        [FromBody] CreateProductReviewRequest? request,
        CancellationToken cancellationToken = default)
    {
        return await SubmitCustomerReviewCoreAsync(productId, request, cancellationToken);
    }

    [Authorize]
    [HttpPost("reviews")]
    [HttpPost("/api/products/reviews")]
    public async Task<IActionResult> AddReview(
        [FromBody] CreateProductReviewRequest? request,
        CancellationToken cancellationToken = default)
    {
        return await SubmitCustomerReviewCoreAsync(request?.ProductId ?? 0, request, cancellationToken);
    }

    private async Task<IActionResult> SubmitCustomerReviewCoreAsync(
        long productId,
        CreateProductReviewRequest? request,
        CancellationToken cancellationToken)
    {
        var userId = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                     ?? User?.FindFirst("sub")?.Value;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Unauthorized(new { message = "احراز هویت برای ثبت دیدگاه الزامی است." });
        }

        if (request == null)
        {
            return BadRequest(new { message = "اطلاعات دیدگاه الزامی است." });
        }

        var claimName = User?.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value
                        ?? User?.FindFirst("name")?.Value;

        try
        {
            var result = await _reviewService.SubmitCustomerReviewAsync(
                productId,
                userId,
                claimName,
                request,
                cancellationToken);

            return StatusCode(StatusCodes.Status201Created, new
            {
                review = result.Review,
                isUpdated = result.IsUpdated,
                message = result.Message
            });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("reviews/admin")]
    [HttpGet("/api/products/reviews/admin")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> GetAdminReviews(
        [FromQuery] string? status = "Pending",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _reviewService.GetAdminReviewsPagedAsync(status, search, page, pageSize, cancellationToken);
        return Ok(result);
    }

    [HttpPatch("reviews/{id:long}/moderate")]
    [HttpPatch("/api/products/reviews/{id:long}/moderate")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> ModerateReview(
        long id,
        [FromBody] ModerateReviewRequest? request,
        CancellationToken cancellationToken = default)
    {
        if (request == null)
        {
            return BadRequest(new { message = "اطلاعات بررسی دیدگاه الزامی است." });
        }

        var moderatorUserId = User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                              ?? User?.FindFirst("sub")?.Value
                              ?? string.Empty;

        try
        {
            var moderated = await _reviewService.ModerateReviewAsync(id, request, moderatorUserId, cancellationToken);
            _homeCacheService.Invalidate();
            return Ok(moderated);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("reviews")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> GetAllReviews()
    {
        var reviews = await _reviewService.GetAllReviewsAsync();
        return Ok(reviews);
    }

    [HttpGet("reviews/{id:long}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> GetReviewById(long id)
    {
        var review = await _reviewService.GetReviewByIdAsync(id);
        return Ok(review);
    }

    [HttpPut("reviews/{id:long}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateReview(long id, ProductReviewDto reviewDto)
    {
        if (id != reviewDto.Id) return BadRequest();
        await _reviewService.UpdateReviewAsync(reviewDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("reviews/{id:long}")]
    [HttpDelete("/api/products/reviews/{id:long}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteReview(long id)
    {
        await _reviewService.DeleteReviewAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    // ProductReview Search Operations (public endpoints return ONLY approved reviews)
    [AllowAnonymous]
    [HttpGet("reviews/search/product")]
    [HttpGet("/api/products/reviews/search/product")]
    public async Task<IActionResult> SearchReviewsByProductId(int productId)
    {
        var reviews = await _reviewService.SearchReviewsByProductIdAsync(productId);
        return Ok(reviews);
    }

    [AllowAnonymous]
    [HttpGet("reviews/search/rating")]
    [HttpGet("/api/products/reviews/search/rating")]
    public async Task<IActionResult> SearchReviewsByRating(int minRating, int maxRating)
    {
        var reviews = await _reviewService.SearchReviewsByRatingAsync(minRating, maxRating);
        return Ok(reviews);
    }

    // ProductStock CRUD Operations
    [AllowAnonymous]
    [HttpGet("stocks/{id}")]
    public async Task<IActionResult> GetStockById(int id)
    {
        var stock = await _stockService.GetStockByIdAsync(id);
        return Ok(stock);
    }

    [HttpPost("stocks")]
    [RequirePermission(PermissionCatalog.InventoryStockWrite, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> AddStock(ProductStockDto stockDto)
    {
        await _stockService.AddStockAsync(stockDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetStockById), new { id = stockDto.Id }, stockDto);
    }

    [HttpPut("stocks/{id}")]
    [RequirePermission(PermissionCatalog.InventoryStockUpdate, PermissionCatalog.InventoryStockWrite, PermissionCatalog.CatalogProductsUpdate)]
    public async Task<IActionResult> UpdateStock(int id, ProductStockDto stockDto)
    {
        if (id != stockDto.Id) return BadRequest();
        await _stockService.UpdateStockAsync(stockDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("stocks/{id}")]
    [RequirePermission(PermissionCatalog.InventoryStockDelete, PermissionCatalog.InventoryStockWrite, PermissionCatalog.CatalogProductsDelete)]
    public async Task<IActionResult> DeleteStock(int id)
    {
        await _stockService.DeleteStockAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    // ProductStock Search Operations
    [AllowAnonymous]
    [HttpGet("stocks/search/product")]
    public async Task<IActionResult> SearchStockByProductId(int productId)
    {
        var stock = await _stockService.SearchStockByProductIdAsync(productId);
        return Ok(stock);
    }

    [AllowAnonymous]
    [HttpGet("stocks/search/low")]
    public async Task<IActionResult> SearchLowStock(int threshold)
    {
        var stocks = await _stockService.SearchLowStockAsync(threshold);
        return Ok(stocks);
    }

    // ProductVariant CRUD Operations
    [AllowAnonymous]
    [HttpGet("variants")]
    public async Task<IActionResult> GetAllVariants()
    {
        var variants = await _variantService.GetAllVariantsAsync();
        return Ok(variants);
    }

    [AllowAnonymous]
    [HttpGet("variants/{id}")]
    public async Task<IActionResult> GetVariantById(int id)
    {
        var variant = await _variantService.GetVariantByIdAsync(id);
        return Ok(variant);
    }

    [HttpPost("variants")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> AddVariant(ProductVariantDto variantDto)
    {
        await _variantService.AddVariantAsync(variantDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetVariantById), new { id = variantDto.Id }, variantDto);
    }

    [HttpPut("variants/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateVariant(int id, ProductVariantDto variantDto)
    {
        if (id != variantDto.Id) return BadRequest();
        await _variantService.UpdateVariantAsync(variantDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("variants/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteVariant(int id)
    {
        await _variantService.DeleteVariantAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    // ProductVariant Search Operations
    [AllowAnonymous]
    [HttpGet("variants/search/product")]
    public async Task<IActionResult> SearchVariantsByProductId(int productId)
    {
        var variants = await _variantService.SearchVariantsByProductIdAsync(productId);
        return Ok(variants);
    }

    [AllowAnonymous]
    [HttpGet("variants/search/name")]
    public async Task<IActionResult> SearchVariantsByName(string variantName)
    {
        var variants = await _variantService.SearchVariantsByNameAsync(variantName);
        return Ok(variants);
    }


    //**************//
    [AllowAnonymous]
    [HttpGet("images")]
    public async Task<IActionResult> GetAllImages()
    {
        var images = await _imageService.GetAllImagesAsync();
        return Ok(images);
    }

    [AllowAnonymous]
    [HttpGet("images/{id}")]
    public async Task<IActionResult> GetImageById(int id)
    {
        var image = await _imageService.GetImageByIdAsync(id);
        return Ok(image);
    }


    [HttpPost("images")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> AddImage(ProductImageDto imageDto)
    {
        await _imageService.AddImageAsync(imageDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetImageById), new { id = imageDto.Id }, imageDto);
    }

    [HttpPost("images/upload")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> UploadImage(
        [FromForm] ProductImageUploadRequest request,
        CancellationToken cancellationToken = default)
    {
        var file = request.File ?? Request?.Form?.Files.FirstOrDefault();
        if (file == null || file.Length == 0)
            return BadRequest(new { message = "Image file is required." });

        var saved = await _imageHelper.SaveUploadedImageAsync(
            file,
            ProductImageSubFolder,
            "product",
            new ImageSaveOptions(MaxWidth: 1200, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 400),
            cancellationToken);

        if (request.ProductId > 0)
        {
            var imageDto = new ProductImageDto
            {
                ProductId = request.ProductId,
                ImageUrl = saved.Url,
                IsPrimary = request.IsPrimary
            };
            await _imageService.AddImageAsync(imageDto);
            _homeCacheService.Invalidate();

            return CreatedAtAction(nameof(GetImageById), new { id = imageDto.Id }, new
            {
                id = imageDto.Id,
                productId = imageDto.ProductId,
                isPrimary = imageDto.IsPrimary,
                imageUrl = saved.Url,
                url = saved.Url,
                thumbUrl = saved.ThumbUrl
            });
        }

        return Ok(new MediaUploadResponseDto(saved.Url, saved.ThumbUrl));
    }

    [HttpPut("images/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateImage(int id, ProductImageDto imageDto)
    {
        if (id != imageDto.Id) return BadRequest();
        await _imageService.UpdateImageAsync(imageDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("images/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteImage(int id)
    {
        await _imageService.DeleteImageAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("images/search/product")]
    public async Task<IActionResult> SearchImagesByProductId(int productId)
    {
        var images = await _imageService.SearchImagesByProductIdAsync(productId);
        return Ok(images);
    }

    [AllowAnonymous]
    [HttpGet("images/search/primary")]
    public async Task<IActionResult> SearchImagesByPrimary(bool isPrimary)
    {
        var images = await _imageService.SearchImagesByPrimaryAsync(isPrimary);
        return Ok(images);
    }

    // ProductSupplier CRUD Operations
    [AllowAnonymous]
    [HttpGet("product-suppliers")]
    public async Task<IActionResult> GetAllProductSuppliers()
    {
        var productSuppliers = await _supplierService.GetAllProductSuppliersAsync();
        return Ok(productSuppliers);
    }

    [AllowAnonymous]
    [HttpGet("product-suppliers/{productId}/{supplierId}")]
    public async Task<IActionResult> GetProductSupplierById(int productId, int supplierId)
    {
        var productSupplier = await _supplierService.GetProductSupplierByIdAsync(productId, supplierId);
        return Ok(productSupplier);
    }

    [HttpPost("product-suppliers")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> AddProductSupplier(ProductSupplierDto productSupplierDto)
    {
        await _supplierService.AddProductSupplierAsync(productSupplierDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetProductSupplierById), new { productId = productSupplierDto.ProductId, supplierId = productSupplierDto.SupplierId }, productSupplierDto);
    }

    [HttpPut("product-suppliers/{productId}/{supplierId}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateProductSupplier(int productId, int supplierId, ProductSupplierDto productSupplierDto)
    {
        if (productId != productSupplierDto.ProductId || supplierId != productSupplierDto.SupplierId) return BadRequest();
        await _supplierService.UpdateProductSupplierAsync(productSupplierDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("product-suppliers/{productId}/{supplierId}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteProductSupplier(int productId, int supplierId)
    {
        await _supplierService.DeleteProductSupplierAsync(productId, supplierId);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("product-suppliers/search/product")]
    public async Task<IActionResult> SearchProductSuppliersByProductId(int productId)
    {
        var productSuppliers = await _supplierService.SearchProductSuppliersByProductIdAsync(productId);
        return Ok(productSuppliers);
    }

    [AllowAnonymous]
    [HttpGet("product-suppliers/search/supplier")]
    public async Task<IActionResult> SearchProductSuppliersBySupplierId(int supplierId)
    {
        var productSuppliers = await _supplierService.SearchProductSuppliersBySupplierIdAsync(supplierId);
        return Ok(productSuppliers);
    }


    [AllowAnonymous]
    [HttpGet("product-tags")]
    public async Task<IActionResult> GetAllProductTags()
    {
        var productTags = await _tagService.GetAllProductTagsAsync();
        return Ok(productTags);
    }

    [AllowAnonymous]
    [HttpGet("product-tags/{productId}/{tagId}")]
    public async Task<IActionResult> GetProductTagById(int productId, int tagId)
    {
        var productTag = await _tagService.GetProductTagByIdAsync(productId, tagId);
        return Ok(productTag);
    }

    [HttpPost("product-tags")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> AddProductTag(ProductTagDto productTagDto)
    {
        await _tagService.AddProductTagAsync(productTagDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetProductTagById), new { productId = productTagDto.ProductId, tagId = productTagDto.TagId }, productTagDto);
    }

    [HttpPut("product-tags/{productId}/{tagId}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateProductTag(int productId, int tagId, ProductTagDto productTagDto)
    {
        if (productId != productTagDto.ProductId || tagId != productTagDto.TagId) return BadRequest();
        await _tagService.UpdateProductTagAsync(productTagDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("product-tags/{productId}/{tagId}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteProductTag(int productId, int tagId)
    {
        await _tagService.DeleteProductTagAsync(productId, tagId);
        _homeCacheService.Invalidate();
        return NoContent();
    }


    [AllowAnonymous]
    [HttpGet("product-tags/search/product")]
    public async Task<IActionResult> SearchProductTagsByProductId(int productId)
    {
        var productTags = await _tagService.SearchProductTagsByProductIdAsync(productId);
        return Ok(productTags);
    }

    [AllowAnonymous]
    [HttpGet("product-tags/search/tag")]
    public async Task<IActionResult> SearchProductTagsByTagId(int tagId)
    {
        var productTags = await _tagService.SearchProductTagsByTagIdAsync(tagId);
        return Ok(productTags);
    }

    // ProductUnitPrice CRUD Operations
    [AllowAnonymous]
    [HttpGet("unit-prices")]
    public async Task<IActionResult> GetAllUnitPrices()
    {
        var unitPrices = await _unitPriceService.GetAllUnitPricesAsync();
        return Ok(unitPrices);
    }

    [AllowAnonymous]
    [HttpGet("unit-prices/{id}")]
    public async Task<IActionResult> GetUnitPriceById(int id)
    {
        var unitPrice = await _unitPriceService.GetUnitPriceByIdAsync(id);
        return Ok(unitPrice);
    }

    [HttpPost("unit-prices")]
    [RequirePermission(PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> AddUnitPrice(ProductUnitPriceDto unitPriceDto)
    {
        await _unitPriceService.AddUnitPriceAsync(unitPriceDto);
        _homeCacheService.Invalidate();
        return CreatedAtAction(nameof(GetUnitPriceById), new { id = unitPriceDto.Id }, unitPriceDto);
    }

    [HttpPut("unit-prices/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsUpdate, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> UpdateUnitPrice(int id, ProductUnitPriceDto unitPriceDto)
    {
        if (id != unitPriceDto.Id) return BadRequest();
        await _unitPriceService.UpdateUnitPriceAsync(unitPriceDto);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [HttpDelete("unit-prices/{id}")]
    [RequirePermission(PermissionCatalog.CatalogProductsDelete, PermissionCatalog.CatalogProductsWrite)]
    public async Task<IActionResult> DeleteUnitPrice(int id)
    {
        await _unitPriceService.DeleteUnitPriceAsync(id);
        _homeCacheService.Invalidate();
        return NoContent();
    }

    [AllowAnonymous]
    [HttpGet("unit-prices/search/product")]
    public async Task<IActionResult> SearchUnitPricesByProductId(int productId)
    {
        var unitPrices = await _unitPriceService.SearchUnitPricesByProductIdAsync(productId);
        return Ok(unitPrices);
    }

    [AllowAnonymous]
    [HttpGet("unit-prices/search/price")]
    public async Task<IActionResult> SearchUnitPricesByPriceRange(decimal minPrice, decimal maxPrice)
    {
        var unitPrices = await _unitPriceService.SearchUnitPricesByPriceRangeAsync(minPrice, maxPrice);
        return Ok(unitPrices);
    }
}

public sealed class ProductImageUploadRequest
{
    public IFormFile? File { get; set; }
    public int ProductId { get; set; }
    public bool IsPrimary { get; set; }
}