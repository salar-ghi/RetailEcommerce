namespace Application.Common;

public static class SeoCacheKeys
{
    public const string SitemapXml = "seo:sitemap:xml";
    public const string RenderVersion = "seo:render:version";

    public static readonly TimeSpan SitemapTtl = TimeSpan.FromHours(1);
    public static readonly TimeSpan RenderTtl = TimeSpan.FromMinutes(10);

    public static string HomeRender(string version) => $"seo:render:v{version}:home";
    public static string OffersRender(string version) => $"seo:render:v{version}:offers";
    public static string ProductRender(long productId) => $"seo:render:product:{productId}";
    public static string CategoryRender(string version, string normalizedSlug) =>
        $"seo:render:v{version}:cat:{normalizedSlug}";
}
