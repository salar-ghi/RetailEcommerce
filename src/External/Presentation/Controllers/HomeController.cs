using Presentation.Helpers;

namespace Presentation.Controllers;

[Route("api/[controller]")]
[ApiController]
public class HomeController : ControllerBase
{
    private readonly IHomeService _homeService;
    private readonly IHomeCacheService _homeCacheService;

    public HomeController(
        IHomeService homeService,
        IHomeCacheService homeCacheService)
    {
        _homeService = homeService;
        _homeCacheService = homeCacheService;
    }

    [HttpGet("Index")]
    public async Task<IActionResult> Index(
        [FromQuery] string? device = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedDevice = _homeCacheService.NormalizeDevice(device);

        var envelope = await _homeCacheService.GetOrCreateEnvelopeAsync(
            normalizedDevice,
            ct => _homeService.BuildHomeIndexAsync(normalizedDevice, ct),
            cancellationToken);

        return HttpCachingHelper.OkWithPublicCacheOrNotModified(
            this,
            envelope.Payload,
            envelope.ETag,
            HttpCachingHelper.HomePublicCacheControlValue);
    }
}
