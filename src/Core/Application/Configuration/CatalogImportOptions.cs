namespace Application.Configuration;

/// <summary>
/// Configuration options bound from the "CatalogImport" section for external product URL scraping,
/// optional egress proxy routing, optional headless/edge scraper worker fallback, and rate limiting.
/// </summary>
public sealed class CatalogImportOptions
{
    public const string SectionName = "CatalogImport";

    /// <summary>Optional HTTP/HTTPS/SOCKS5 egress proxy URL (e.g. http://proxy:3128 or socks5://1.2.3.4:1080).</summary>
    public string? ProxyUrl { get; set; }

    /// <summary>Optional proxy authentication username.</summary>
    public string? ProxyUsername { get; set; }

    /// <summary>Optional proxy authentication password.</summary>
    public string? ProxyPassword { get; set; }

    /// <summary>Optional fallback headless/edge scraper microservice endpoint.</summary>
    public string? ScraperWorkerUrl { get; set; }

    /// <summary>Optional API key sent via X-API-Key header to the scraper worker.</summary>
    public string? ScraperWorkerApiKey { get; set; }

    /// <summary>Per-request HTTP timeout in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>Number of automatic retries on transient errors (429/502/503/timeouts).</summary>
    public int RetryCount { get; set; } = 2;

    /// <summary>Sliding-window rate limit per minute for product URL import requests.</summary>
    public int RateLimitPerMinute { get; set; } = 15;

    /// <summary>
    /// Enables automatic local headless Chromium/Edge fallback (via Chrome DevTools Protocol)
    /// when HTTP API/HTML strategies hit WAF 403 or JS challenges and a browser binary is installed.
    /// </summary>
    public bool EnableHeadlessBrowserFallback { get; set; } = true;

    /// <summary>Optional explicit path to chrome.exe / msedge.exe / chromium binary.</summary>
    public string? BrowserExecutablePath { get; set; }
}
