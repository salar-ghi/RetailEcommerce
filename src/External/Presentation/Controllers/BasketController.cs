namespace Presentation.Controllers;

using Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Presentation.Helpers;

[ApiController]
[Route("api/[controller]")]
[PrivateNoStore]
public class BasketController : ControllerBase
{
    private readonly IBasketService _basketService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IImageHelper _imageHelper;

    public BasketController(
        IBasketService basketService,
        ICurrentUserService currentUserService,
        IImageHelper imageHelper)
    {
        _basketService = basketService;
        _currentUserService = currentUserService;
        _imageHelper = imageHelper;
    }

    [HttpGet("{userId}")]
    public async Task<ActionResult<BasketDto>> GetBasket(string userId)
    {
        var basket = await _basketService.GetBasketAsync(ResolveBasketOwner(userId));
        NormalizeBasketImages(basket);
        return Ok(basket);
    }

    [HttpPost("{userId}/items")]
    public async Task<ActionResult<BasketDto>> AddItem(string userId, [FromBody] AddItemRequest request)
    {
        var basket = await _basketService.AddItemToBasketAsync(ResolveBasketOwner(userId), request.ProductId, request.Quantity);
        NormalizeBasketImages(basket);
        return Ok(basket);
    }

    [HttpPut("{userId}/items")]
    public async Task<ActionResult<BasketDto>> UpdateItemQuantity(string userId, [FromBody] UpdateQuantityRequest request)
    {
        var basket = await _basketService.UpdateItemQuantityAsync(ResolveBasketOwner(userId), request.ProductId, request.Quantity);
        NormalizeBasketImages(basket);
        return Ok(basket);
    }

    [HttpDelete("{userId}/items/{productId:long}")]
    public async Task<ActionResult<BasketDto>> RemoveItem(string userId, long productId)
    {
        var basket = await _basketService.RemoveItemFromBasketAsync(ResolveBasketOwner(userId), productId);
        NormalizeBasketImages(basket);
        return Ok(basket);
    }

    [HttpDelete("{userId}")]
    public async Task<IActionResult> ClearBasket(string userId)
    {
        await _basketService.ClearBasketAsync(ResolveBasketOwner(userId));
        return Ok();
    }

    [Authorize]
    [HttpPost("merge")]
    public async Task<ActionResult<BasketDto>> MergeBasket([FromBody] MergeBasketRequest request)
    {
        if (request is null ||
            string.IsNullOrWhiteSpace(request.GuestId) ||
            string.IsNullOrWhiteSpace(request.UserId))
        {
            return BadRequest(new { message = "guestId and userId are required." });
        }

        var currentUserId = _currentUserService.UserId;
        if (string.IsNullOrWhiteSpace(currentUserId) ||
            !string.Equals(request.UserId.Trim(), currentUserId.Trim(), StringComparison.Ordinal))
        {
            return Forbid();
        }

        var merged = await _basketService.MergeGuestBasketAsync(request.GuestId.Trim(), currentUserId.Trim());
        NormalizeBasketImages(merged);
        return Ok(merged);
    }

    // Logged-in clients must always use the identity in their validated token,
    // rather than a stale guest id supplied in the URL. Guests continue to use
    // the route value as their anonymous basket key.
    private string ResolveBasketOwner(string routeUserId) =>
        string.IsNullOrWhiteSpace(_currentUserService.UserId) ? routeUserId : _currentUserService.UserId;

    // Never return Base64 blobs in basket JSON; expose clean relative media/thumbnail paths.
    private void NormalizeBasketImages(BasketDto basket)
    {
        foreach (var item in basket.Items)
        {
            item.CoverImage = NormalizeImagePath(item.CoverImage);
            item.imageUrl = NormalizeImagePath(item.imageUrl) ?? item.CoverImage;
        }
    }

    private string? NormalizeImagePath(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
            return null;

        if (image.TrimStart().StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;

        var normalized = _imageHelper.NormalizeMediaPath(image)
            ?? image.Trim().Replace('\\', '/').TrimStart('/');

        return _imageHelper.GetThumbnailUrl(normalized) ?? normalized;
    }
}

public class AddItemRequest
{
    public long ProductId { get; set; }
    public int Quantity { get; set; }
}

public class UpdateQuantityRequest
{
    public long ProductId { get; set; }
    public int Quantity { get; set; }
}

public class MergeBasketRequest
{
    public string GuestId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
}
