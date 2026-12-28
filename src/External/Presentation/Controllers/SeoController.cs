using Microsoft.AspNetCore.Authorization;

namespace Presentation.Controllers;

/// <summary>
/// Dynamic SEO endpoints for search engine sitemaps and crawler/bot HTML pre-rendering.
/// </summary>
/// <remarks>
/// Nginx storefront configuration (for https://bazarazad.shop -> SPA + bot/sitemap proxy to https://api.bazarazad.shop):
///
/// <code>
/// # In http { ... }:
/// map $http_user_agent $is_seo_bot {
///     default 0;
///     ~*(Googlebot|bingbot|Torob|Emalls|TelegramBot|WhatsApp|Twitterbot|facebookexternalhit) 1;
/// }
///
/// # In server { server_name bazarazad.shop www.bazarazad.shop; ... }:
/// location = /sitemap.xml {
///     proxy_pass https://api.bazarazad.shop/api/Seo/sitemap.xml;
///     proxy_ssl_server_name on;
///     proxy_set_header Host api.bazarazad.shop;
///     proxy_set_header X-Real-IP $remote_addr;
///     proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
///     proxy_set_header X-Forwarded-Proto $scheme;
/// }
///
/// location @seo_prerender {
///     proxy_pass https://api.bazarazad.shop/api/Seo/render?path=$request_uri;
///     proxy_ssl_server_name on;
///     proxy_set_header Host api.bazarazad.shop;
///     proxy_set_header X-Real-IP $remote_addr;
///     proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
///     proxy_set_header X-Forwarded-Proto $scheme;
///     proxy_set_header User-Agent $http_user_agent;
///     add_header Vary "User-Agent" always;
/// }
///
/// location ~ ^/(product|category)/ {
///     add_header Vary "User-Agent" always;
///     if ($is_seo_bot) {
///         error_page 418 = @seo_prerender;
///         return 418;
///     }
///     try_files $uri $uri/ /index.html;
/// }
/// </code>
/// </remarks>
[ApiController]
[Route("api/[controller]")]
[AllowAnonymous]
public class SeoController : ControllerBase
{
    private readonly ISeoService _seoService;

    public SeoController(ISeoService seoService)
    {
        _seoService = seoService;
    }

    [AllowAnonymous]
    [HttpGet("sitemap.xml")]
    [HttpGet("/sitemap.xml")]
    public async Task<IActionResult> GetSitemap(CancellationToken cancellationToken = default)
    {
        var xml = await _seoService.GetSitemapXmlAsync(cancellationToken);

        if (Response is not null)
        {
            Response.Headers.CacheControl = "public, max-age=3600";
        }

        return Content(xml, "application/xml", Encoding.UTF8);
    }

    [AllowAnonymous]
    [HttpGet("render")]
    public async Task<IActionResult> Render(
        [FromQuery] string? path = "/",
        CancellationToken cancellationToken = default)
    {
        var result = await _seoService.RenderPathAsync(path, cancellationToken);
        var byteCount = Encoding.UTF8.GetByteCount(result.Html);

        if (Response is not null)
        {
            Response.Headers.CacheControl = result.StatusCode == StatusCodes.Status200OK
                ? "public, max-age=600"
                : "no-store";
            Response.ContentLength = byteCount;
        }

        return new ContentResult
        {
            StatusCode = result.StatusCode,
            Content = result.Html,
            ContentType = "text/html; charset=utf-8"
        };
    }
}
