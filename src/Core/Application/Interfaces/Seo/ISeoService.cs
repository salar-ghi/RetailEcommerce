namespace Application.Interfaces;

public sealed record SeoRenderResult(int StatusCode, string Html);

public interface ISeoService
{
    Task<string> GetSitemapXmlAsync(CancellationToken cancellationToken = default);
    Task<SeoRenderResult> RenderPathAsync(string? path, CancellationToken cancellationToken = default);
}
