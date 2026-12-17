using System.Net;

namespace Application.Interfaces;

public sealed record BrowserFetchResult(
    bool Success,
    string ContentType,
    string Body,
    HttpStatusCode? StatusCode = null,
    string? ErrorDetail = null);

/// <summary>
/// Optional local headless Chromium/Edge fetcher via Chrome DevTools Protocol (CDP),
/// used as an automated fallback when raw HTTP clients are blocked by TLS fingerprinting or JS challenges.
/// </summary>
public interface IBrowserProductFetcher
{
    bool IsAvailable { get; }

    Task<BrowserFetchResult> FetchDigikalaProductAsync(
        Uri pageUri,
        string externalProductId,
        CancellationToken cancellationToken = default);
}
