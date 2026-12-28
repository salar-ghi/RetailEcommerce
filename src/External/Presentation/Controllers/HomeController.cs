using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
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

        envelope = envelope.EnsureEncoded();

        if (Response is not null)
        {
            Response.Headers.CacheControl = HttpCachingHelper.HomePublicCacheControlValue;
            Response.Headers.ETag = envelope.ETag;
            Response.Headers.Vary = "Accept-Encoding";
        }

        if (HttpCachingHelper.IsNotModified(Request, envelope.ETag))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        var encoding = ResolvePreferredEncoding(Request?.Headers.AcceptEncoding);
        var bodyBytes = encoding switch
        {
            ResponsePayloadEncoding.Brotli => envelope.BrotliBytes,
            ResponsePayloadEncoding.Gzip => envelope.GzipBytes,
            _ => envelope.JsonBytes
        };

        if (Response is not null)
        {
            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = "application/json; charset=utf-8";

            if (encoding == ResponsePayloadEncoding.Brotli)
            {
                Response.Headers.ContentEncoding = "br";
            }
            else if (encoding == ResponsePayloadEncoding.Gzip)
            {
                Response.Headers.ContentEncoding = "gzip";
            }

            Response.ContentLength = bodyBytes.Length;

            if (bodyBytes.Length > 0 && (Request is null || !HttpMethods.IsHead(Request.Method)))
            {
                await Response.Body.WriteAsync(bodyBytes.AsMemory(), cancellationToken);
            }
        }

        return new EmptyResult();
    }

    private enum ResponsePayloadEncoding : byte
    {
        Identity = 0,
        Gzip = 1,
        Brotli = 2
    }

    private static ResponsePayloadEncoding ResolvePreferredEncoding(StringValues? acceptEncoding)
    {
        if (!acceptEncoding.HasValue || acceptEncoding.Value.Count == 0)
        {
            return ResponsePayloadEncoding.Identity;
        }

        if (acceptEncoding.Value.Count == 1)
        {
            var single = acceptEncoding.Value[0];
            if (string.IsNullOrWhiteSpace(single))
            {
                return ResponsePayloadEncoding.Identity;
            }

            if (!single.Contains(';', StringComparison.Ordinal))
            {
                if (ContainsEncodingToken(single, "br") || ContainsEncodingToken(single, "*"))
                {
                    return ResponsePayloadEncoding.Brotli;
                }

                if (ContainsEncodingToken(single, "gzip"))
                {
                    return ResponsePayloadEncoding.Gzip;
                }

                return ResponsePayloadEncoding.Identity;
            }
        }

        if (!StringWithQualityHeaderValue.TryParseList(acceptEncoding.Value, out var parsed))
        {
            return ResponsePayloadEncoding.Identity;
        }

        double? brQ = null;
        double? gzipQ = null;
        double? starQ = null;

        foreach (var item in parsed)
        {
            var token = item.Value.Value;
            if (string.IsNullOrWhiteSpace(token))
            {
                continue;
            }

            var q = item.Quality ?? 1.0;
            if (token.Equals("br", StringComparison.OrdinalIgnoreCase))
            {
                brQ = q;
            }
            else if (token.Equals("gzip", StringComparison.OrdinalIgnoreCase))
            {
                gzipQ = q;
            }
            else if (token.Equals("*", StringComparison.Ordinal))
            {
                starQ = q;
            }
        }

        if ((brQ ?? starQ ?? 0.0) > 0.0)
        {
            return ResponsePayloadEncoding.Brotli;
        }

        if ((gzipQ ?? starQ ?? 0.0) > 0.0)
        {
            return ResponsePayloadEncoding.Gzip;
        }

        return ResponsePayloadEncoding.Identity;
    }

    private static bool ContainsEncodingToken(ReadOnlySpan<char> header, string target)
    {
        while (!header.IsEmpty)
        {
            var commaIdx = header.IndexOf(',');
            ReadOnlySpan<char> token;
            if (commaIdx < 0)
            {
                token = header;
                header = ReadOnlySpan<char>.Empty;
            }
            else
            {
                token = header[..commaIdx];
                header = header[(commaIdx + 1)..];
            }

            if (token.Trim().Equals(target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
