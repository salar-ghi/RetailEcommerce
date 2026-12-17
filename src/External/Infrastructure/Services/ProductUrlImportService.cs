using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Application.Common;
using Application.Configuration;
using Application.DTOs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

public sealed class ProductUrlImportService : IProductUrlImportService
{
    public const string ScraperWorkerHttpClientName = "CatalogScraperWorkerClient";
    public const int MaxHtmlBytes = 5 * 1024 * 1024;   // 5 MB
    public const int MaxJsonBytes = 8 * 1024 * 1024;   // 8 MB
    public const int MaxImageBytes = 10 * 1024 * 1024; // 10 MB
    public const int MaxBatchImageConcurrency = 4;
    public const int MaxBatchImageCount = 40;
    public static readonly TimeSpan ImportCacheDuration = TimeSpan.FromMinutes(30);

    public const string StrategyDigikalaV2Api = "digikala-v2-api";
    public const string StrategyDigikalaHtml = "digikala-html";
    public const string StrategyDigikalaHtmlNextData = "digikala-html-next-data";
    public const string StrategyDigikalaHtmlNextFlight = "digikala-html-next-flight";
    public const string StrategyDigikalaHtmlJsonLd = "digikala-html-json-ld";
    public const string StrategyDigikalaBrowserCdp = "digikala-browser-cdp";
    public const string StrategyScraperWorker = "scraper-worker";
    public const string StrategyDirectHttp = "direct-http";
    public const string StrategyClientPayload = "client-payload";
    public const string StrategyClientHtml = "client-html";

    private static readonly JsonSerializerOptions WorkerJsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<HttpClient> FallbackWorkerHttpClient = new(() => new HttpClient(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        UseCookies = false
    }));

    private static readonly Regex DigikalaProductIdRegex = new(
        @"dkp-(?<id>\d{1,20})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DigitsOnlyRegex = new(
        @"^\d{1,20}$",
        RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedPlatforms = new(StringComparer.OrdinalIgnoreCase)
    {
        "digikala",
        "torob",
        "basalam",
        "tecnolife",
        "generic"
    };

    private readonly ISafeExternalHttpClient _externalHttpClient;
    private readonly IImageHelper _imageHelper;
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<ProductUrlImportService>? _logger;
    private readonly CatalogImportOptions _options;
    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly IBrowserProductFetcher? _browserFetcher;

    public ProductUrlImportService(
        ISafeExternalHttpClient externalHttpClient,
        IImageHelper imageHelper,
        IMemoryCache memoryCache,
        ILogger<ProductUrlImportService>? logger = null,
        IOptions<CatalogImportOptions>? options = null,
        IHttpClientFactory? httpClientFactory = null,
        IBrowserProductFetcher? browserFetcher = null)
    {
        _externalHttpClient = externalHttpClient ?? throw new ArgumentNullException(nameof(externalHttpClient));
        _imageHelper = imageHelper ?? throw new ArgumentNullException(nameof(imageHelper));
        _memoryCache = memoryCache ?? throw new ArgumentNullException(nameof(memoryCache));
        _logger = logger;
        _options = options?.Value ?? new CatalogImportOptions();
        _httpClientFactory = httpClientFactory;
        _browserFetcher = browserFetcher;
    }

    public async Task<ImportProductFromUrlResponseDto> ImportFromUrlAsync(
        ImportProductFromUrlRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sourceUri = SafeExternalUrlValidator.ValidateUrl(request.Url);
        var platform = ResolvePlatform(request.Platform, sourceUri);
        var externalProductId = ResolveExternalProductId(platform, request.ExternalProductId, sourceUri);
        var externalVariantId = string.IsNullOrWhiteSpace(request.ExternalVariantId)
            ? TryExtractQueryParam(sourceUri, "variant_id")
            : request.ExternalVariantId.Trim();

        var cacheTargetUri = platform == "digikala" && !string.IsNullOrEmpty(externalProductId)
            ? new Uri($"https://api.digikala.com/v2/product/{externalProductId}/")
            : StripFragment(sourceUri);

        var normalizedCacheUrl = NormalizeUrlForCacheKey(cacheTargetUri);
        var cacheKey = BuildCacheKey(normalizedCacheUrl);

        if (TryBuildClientSuppliedResponse(
                request,
                platform,
                externalProductId,
                externalVariantId,
                out var clientSuppliedResult))
        {
            CacheImportResponse(cacheKey, clientSuppliedResult);
            return clientSuppliedResult;
        }

        if (_memoryCache.TryGetValue<ImportProductFromUrlResponseDto>(cacheKey, out var cached) && cached is not null)
        {
            return string.Equals(cached.ExternalVariantId, externalVariantId, StringComparison.Ordinal)
                ? cached
                : cached with
                {
                    ExternalVariantId = externalVariantId,
                    NormalizedProduct = DigikalaPayloadExtractor.ApplySelectedVariant(
                        cached.NormalizedProduct,
                        externalVariantId)
                };
        }

        ImportProductFromUrlResponseDto result;
        if (platform == "digikala" && !string.IsNullOrEmpty(externalProductId))
        {
            result = await ImportDigikalaWithStrategiesAsync(
                sourceUri,
                externalProductId,
                externalVariantId,
                cancellationToken);
        }
        else
        {
            result = await ImportGenericOrFallbackAsync(
                sourceUri,
                platform,
                externalProductId,
                externalVariantId,
                cancellationToken);
        }

        CacheImportResponse(cacheKey, result);
        return result;
    }

    private async Task<ImportProductFromUrlResponseDto> ImportDigikalaWithStrategiesAsync(
        Uri sourceUri,
        string externalProductId,
        string? externalVariantId,
        CancellationToken cancellationToken)
    {
        var tracker = new StrategyAttemptTracker();

        // Strategy 1 (Primary): Digikala v2 Product API
        var apiUri = new Uri($"https://api.digikala.com/v2/product/{externalProductId}/");
        var strategy1Result = await TryExecuteDigikalaApiStrategyAsync(
            apiUri,
            externalProductId,
            externalVariantId,
            tracker,
            cancellationToken);

        if (strategy1Result is not null)
            return strategy1Result;

        if (tracker.IsHardNotFound)
            throw tracker.BuildException();

        // Strategy 2 (Fallback — HTML / __NEXT_DATA__ / JSON-LD)
        var htmlUri = new Uri($"https://www.digikala.com/product/dkp-{externalProductId}/");
        var strategy2Result = await TryExecuteDigikalaHtmlStrategyAsync(
            htmlUri,
            externalProductId,
            externalVariantId,
            tracker,
            cancellationToken);

        if (strategy2Result is not null)
            return strategy2Result;

        // Strategy 2.5 (Fallback — Local Headless Chromium/Edge via CDP to bypass TLS/WAF JS challenges)
        if (_browserFetcher is not null && _browserFetcher.IsAvailable)
        {
            var browserResult = await TryExecuteHeadlessBrowserStrategyAsync(
                htmlUri,
                externalProductId,
                externalVariantId,
                tracker,
                cancellationToken);

            if (browserResult is not null)
                return browserResult;
        }

        // Strategy 3 (Fallback — Optional Headless/Edge Worker)
        if (IsScraperWorkerConfigured())
        {
            var strategy3Result = await TryExecuteScraperWorkerStrategyAsync(
                StripFragment(sourceUri),
                "digikala",
                externalProductId,
                externalVariantId,
                tracker,
                cancellationToken);

            if (strategy3Result is not null)
                return strategy3Result;
        }

        throw tracker.BuildException();
    }

    private async Task<ImportProductFromUrlResponseDto?> TryExecuteDigikalaApiStrategyAsync(
        Uri apiUri,
        string externalProductId,
        string? externalVariantId,
        StrategyAttemptTracker tracker,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _externalHttpClient.GetAsync(
                apiUri,
                MaxJsonBytes,
                "application/json, text/plain;q=0.8",
                cancellationToken);

            var (contentType, payload) = ParseFetchedPayload("digikala", response);
            if (payload is JsonElement rootElement &&
                DigikalaPayloadExtractor.HasDigikalaProductNode(rootElement))
            {
                var normalized = DigikalaPayloadExtractor.ExtractFromDigikalaJson(
                    rootElement,
                    externalProductId,
                    externalVariantId);

                return new ImportProductFromUrlResponseDto
                {
                    Platform = "digikala",
                    ContentType = contentType,
                    RawPayload = rootElement,
                    ExternalProductId = externalProductId,
                    ExternalVariantId = externalVariantId,
                    FetchStrategy = StrategyDigikalaV2Api,
                    NormalizedProduct = normalized
                };
            }

            _logger?.LogWarning(
                "Digikala Strategy 1 ({ApiUri}) returned HTTP {StatusCode} without data.product; falling back.",
                apiUri,
                (int)response.StatusCode);

            tracker.RecordFailure(
                StrategyDigikalaV2Api,
                apiUri.DnsSafeHost,
                HttpStatusCode.BadGateway,
                isTimeout: false,
                "missing data.product in v2 API response",
                preserveExistingStatusIfSet: false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning(ex, "Digikala Strategy 1 ({ApiUri}) timed out.", apiUri);
            tracker.RecordFailure(StrategyDigikalaV2Api, apiUri.DnsSafeHost, HttpStatusCode.GatewayTimeout, isTimeout: true, "timeout");
        }
        catch (TimeoutException ex)
        {
            _logger?.LogWarning(ex, "Digikala Strategy 1 ({ApiUri}) timed out.", apiUri);
            tracker.RecordFailure(StrategyDigikalaV2Api, apiUri.DnsSafeHost, HttpStatusCode.GatewayTimeout, isTimeout: true, "timeout");
        }
        catch (HttpRequestException ex)
        {
            _logger?.LogWarning(
                ex,
                "Digikala Strategy 1 ({ApiUri}) failed with status {StatusCode}.",
                apiUri,
                ex.StatusCode);

            var isNotFound = ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;
            tracker.RecordFailure(
                StrategyDigikalaV2Api,
                apiUri.DnsSafeHost,
                ex.StatusCode,
                isTimeout: false,
                ex.StatusCode.HasValue ? $"HTTP {(int)ex.StatusCode.Value}" : ex.Message,
                isHardNotFound: isNotFound);
        }

        return null;
    }

    private async Task<ImportProductFromUrlResponseDto?> TryExecuteDigikalaHtmlStrategyAsync(
        Uri htmlUri,
        string externalProductId,
        string? externalVariantId,
        StrategyAttemptTracker tracker,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _externalHttpClient.GetAsync(
                htmlUri,
                MaxHtmlBytes,
                "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
                cancellationToken);

            var html = DecodeUtf8WithoutBom(response.BodyBytes);
            if (DigikalaPayloadExtractor.TryExtractFromHtml(
                    html,
                    externalProductId,
                    externalVariantId,
                    out var htmlStrategy,
                    out var normalizedRawPayload,
                    out var normalizedProduct))
            {
                return new ImportProductFromUrlResponseDto
                {
                    Platform = "digikala",
                    ContentType = "application/json",
                    RawPayload = normalizedRawPayload,
                    ExternalProductId = externalProductId,
                    ExternalVariantId = externalVariantId,
                    FetchStrategy = htmlStrategy,
                    NormalizedProduct = normalizedProduct
                };
            }

            var diagnosticSummary = DigikalaPayloadExtractor.ClassifyHtmlDiagnostic(html);
            _logger?.LogWarning(
                "Digikala Strategy 2 ({HtmlUri}) returned HTML without structured product data: {Diagnostic}.",
                htmlUri,
                diagnosticSummary);

            tracker.RecordFailure(
                StrategyDigikalaHtml,
                htmlUri.DnsSafeHost,
                HttpStatusCode.BadGateway,
                isTimeout: false,
                diagnosticSummary,
                preserveExistingStatusIfSet: true);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning(ex, "Digikala Strategy 2 ({HtmlUri}) timed out.", htmlUri);
            tracker.RecordFailure(StrategyDigikalaHtml, htmlUri.DnsSafeHost, HttpStatusCode.GatewayTimeout, isTimeout: true, "timeout");
        }
        catch (TimeoutException ex)
        {
            _logger?.LogWarning(ex, "Digikala Strategy 2 ({HtmlUri}) timed out.", htmlUri);
            tracker.RecordFailure(StrategyDigikalaHtml, htmlUri.DnsSafeHost, HttpStatusCode.GatewayTimeout, isTimeout: true, "timeout");
        }
        catch (HttpRequestException ex)
        {
            _logger?.LogWarning(
                ex,
                "Digikala Strategy 2 ({HtmlUri}) failed with status {StatusCode}.",
                htmlUri,
                ex.StatusCode);

            tracker.RecordFailure(
                StrategyDigikalaHtml,
                htmlUri.DnsSafeHost,
                ex.StatusCode,
                isTimeout: false,
                ex.StatusCode.HasValue ? $"HTTP {(int)ex.StatusCode.Value}" : ex.Message);
        }

        return null;
    }

    private async Task<ImportProductFromUrlResponseDto?> TryExecuteHeadlessBrowserStrategyAsync(
        Uri htmlUri,
        string externalProductId,
        string? externalVariantId,
        StrategyAttemptTracker tracker,
        CancellationToken cancellationToken)
    {
        try
        {
            var browserRes = await _browserFetcher!.FetchDigikalaProductAsync(
                htmlUri,
                externalProductId,
                cancellationToken);

            if (browserRes.Success && !string.IsNullOrWhiteSpace(browserRes.Body))
            {
                if (browserRes.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase))
                {
                    using var doc = JsonDocument.Parse(browserRes.Body);
                    if (DigikalaPayloadExtractor.HasDigikalaProductNode(doc.RootElement))
                    {
                        var cloned = doc.RootElement.Clone();
                        var normalized = DigikalaPayloadExtractor.ExtractFromDigikalaJson(
                            cloned,
                            externalProductId,
                            externalVariantId);

                        return new ImportProductFromUrlResponseDto
                        {
                            Platform = "digikala",
                            ContentType = "application/json",
                            RawPayload = cloned,
                            ExternalProductId = externalProductId,
                            ExternalVariantId = externalVariantId,
                            FetchStrategy = StrategyDigikalaBrowserCdp,
                            NormalizedProduct = normalized
                        };
                    }
                }
                else if (DigikalaPayloadExtractor.TryExtractFromHtml(
                             browserRes.Body,
                             externalProductId,
                             externalVariantId,
                             out _,
                             out var normalizedPayload,
                             out var normalizedProduct))
                {
                    return new ImportProductFromUrlResponseDto
                    {
                        Platform = "digikala",
                        ContentType = "application/json",
                        RawPayload = normalizedPayload,
                        ExternalProductId = externalProductId,
                        ExternalVariantId = externalVariantId,
                        FetchStrategy = StrategyDigikalaBrowserCdp,
                        NormalizedProduct = normalizedProduct
                    };
                }

                var htmlDiag = DigikalaPayloadExtractor.ClassifyHtmlDiagnostic(browserRes.Body);
                tracker.RecordFailure(
                    StrategyDigikalaBrowserCdp,
                    htmlUri.DnsSafeHost,
                    browserRes.StatusCode,
                    isTimeout: false,
                    htmlDiag,
                    preserveExistingStatusIfSet: true);
                return null;
            }

            tracker.RecordFailure(
                StrategyDigikalaBrowserCdp,
                htmlUri.DnsSafeHost,
                browserRes.StatusCode,
                isTimeout: browserRes.StatusCode == HttpStatusCode.GatewayTimeout,
                browserRes.ErrorDetail ?? "headless browser returned no product data",
                preserveExistingStatusIfSet: !browserRes.StatusCode.HasValue);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not SsrfValidationException)
        {
            _logger?.LogWarning(ex, "Digikala headless browser CDP fallback failed for {HtmlUri}.", htmlUri);
            tracker.RecordFailure(
                StrategyDigikalaBrowserCdp,
                htmlUri.DnsSafeHost,
                HttpStatusCode.BadGateway,
                isTimeout: false,
                ex.Message,
                preserveExistingStatusIfSet: true);
            return null;
        }
    }

    private async Task<ImportProductFromUrlResponseDto> ImportGenericOrFallbackAsync(
        Uri sourceUri,
        string platform,
        string? externalProductId,
        string? externalVariantId,
        CancellationToken cancellationToken)
    {
        var fetchUri = StripFragment(sourceUri);
        var tracker = new StrategyAttemptTracker();

        try
        {
            var response = await _externalHttpClient.GetAsync(
                fetchUri,
                MaxHtmlBytes,
                "application/json, text/html, application/xhtml+xml;q=0.9",
                cancellationToken);

            var (contentType, payload) = ParseFetchedPayload(platform, response);
            NormalizedImportedProductDto? normalized = null;
            var fetchStrategy = StrategyDirectHttp;

            if (platform == "digikala" && payload is string htmlText &&
                DigikalaPayloadExtractor.TryExtractFromHtml(
                    htmlText,
                    externalProductId,
                    externalVariantId,
                    out var extractedStrategy,
                    out var extractedPayload,
                    out var extractedProduct))
            {
                contentType = "application/json";
                payload = extractedPayload;
                normalized = extractedProduct;
                fetchStrategy = extractedStrategy;
            }
            else if (payload is JsonElement jsonEl)
            {
                normalized = DigikalaPayloadExtractor.ExtractFromWorkerOrDigikalaJson(
                    jsonEl,
                    externalProductId,
                    externalVariantId);
            }

            return new ImportProductFromUrlResponseDto
            {
                Platform = platform,
                ContentType = contentType,
                RawPayload = payload,
                ExternalProductId = externalProductId,
                ExternalVariantId = externalVariantId,
                FetchStrategy = fetchStrategy,
                NormalizedProduct = normalized
            };
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            tracker.RecordFailure(StrategyDirectHttp, fetchUri.DnsSafeHost, HttpStatusCode.GatewayTimeout, isTimeout: true, "timeout");
            _logger?.LogWarning(ex, "External fetch ({FetchUri}) timed out.", fetchUri);
        }
        catch (TimeoutException ex)
        {
            tracker.RecordFailure(StrategyDirectHttp, fetchUri.DnsSafeHost, HttpStatusCode.GatewayTimeout, isTimeout: true, "timeout");
            _logger?.LogWarning(ex, "External fetch ({FetchUri}) timed out.", fetchUri);
        }
        catch (HttpRequestException ex)
        {
            var isNotFound = ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;
            tracker.RecordFailure(
                StrategyDirectHttp,
                fetchUri.DnsSafeHost,
                ex.StatusCode,
                isTimeout: false,
                ex.StatusCode.HasValue ? $"HTTP {(int)ex.StatusCode.Value}" : ex.Message,
                isHardNotFound: isNotFound);

            _logger?.LogWarning(
                ex,
                "External product URL fetch failed for platform {Platform} ({FetchUri}) with status {StatusCode}.",
                platform,
                fetchUri,
                ex.StatusCode);

            if (isNotFound)
                throw tracker.BuildException();
        }

        if (IsScraperWorkerConfigured())
        {
            var workerResult = await TryExecuteScraperWorkerStrategyAsync(
                fetchUri,
                platform,
                externalProductId,
                externalVariantId,
                tracker,
                cancellationToken);

            if (workerResult is not null)
                return workerResult;
        }

        throw tracker.BuildException();
    }

    private async Task<ImportProductFromUrlResponseDto?> TryExecuteScraperWorkerStrategyAsync(
        Uri targetUrl,
        string platform,
        string? externalProductId,
        string? externalVariantId,
        StrategyAttemptTracker tracker,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(_options.ScraperWorkerUrl?.Trim(), UriKind.Absolute, out var workerUri) ||
            (workerUri.Scheme != Uri.UriSchemeHttp && workerUri.Scheme != Uri.UriSchemeHttps))
        {
            tracker.RecordFailure(
                StrategyScraperWorker,
                "scraper-worker",
                HttpStatusCode.BadGateway,
                isTimeout: false,
                "invalid ScraperWorkerUrl configuration",
                preserveExistingStatusIfSet: true);
            return null;
        }

        try
        {
            var client = _httpClientFactory?.CreateClient(ScraperWorkerHttpClientName) ?? FallbackWorkerHttpClient.Value;
            var payloadObject = new
            {
                url = targetUrl.AbsoluteUri,
                platform,
                externalProductId,
                externalVariantId
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, workerUri)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(payloadObject, WorkerJsonOptions),
                    Encoding.UTF8,
                    "application/json")
            };
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            if (!string.IsNullOrWhiteSpace(_options.ScraperWorkerApiKey))
                request.Headers.TryAddWithoutValidation("X-API-Key", _options.ScraperWorkerApiKey.Trim());

            var timeoutSeconds = _options.TimeoutSeconds > 0 ? Math.Clamp(_options.TimeoutSeconds, 5, 120) : 15;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                tracker.RecordFailure(
                    StrategyScraperWorker,
                    workerUri.DnsSafeHost,
                    response.StatusCode,
                    isTimeout: false,
                    $"worker HTTP {(int)response.StatusCode}");
                return null;
            }

            var bytes = await ReadContentWithLimitAsync(response.Content, MaxJsonBytes, timeoutCts.Token);
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement.Clone();

            var normalized = DigikalaPayloadExtractor.ExtractFromWorkerOrDigikalaJson(
                root,
                externalProductId,
                externalVariantId);

            return new ImportProductFromUrlResponseDto
            {
                Platform = platform,
                ContentType = "application/json",
                RawPayload = root,
                ExternalProductId = normalized?.ExternalProductId ?? externalProductId,
                ExternalVariantId = externalVariantId,
                FetchStrategy = StrategyScraperWorker,
                NormalizedProduct = normalized
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _logger?.LogWarning(ex, "Scraper worker Strategy 3 ({WorkerUri}) timed out.", workerUri);
            tracker.RecordFailure(StrategyScraperWorker, workerUri.DnsSafeHost, HttpStatusCode.GatewayTimeout, isTimeout: true, "worker timeout");
            return null;
        }
        catch (TimeoutException ex)
        {
            _logger?.LogWarning(ex, "Scraper worker Strategy 3 ({WorkerUri}) timed out.", workerUri);
            tracker.RecordFailure(StrategyScraperWorker, workerUri.DnsSafeHost, HttpStatusCode.GatewayTimeout, isTimeout: true, "worker timeout");
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ArgumentException)
        {
            _logger?.LogWarning(ex, "Scraper worker Strategy 3 ({WorkerUri}) failed.", workerUri);
            var status = ex is HttpRequestException hre ? hre.StatusCode : HttpStatusCode.BadGateway;
            tracker.RecordFailure(StrategyScraperWorker, workerUri.DnsSafeHost, status, isTimeout: false, ex.Message);
            return null;
        }
    }

    private bool IsScraperWorkerConfigured() =>
        !string.IsNullOrWhiteSpace(_options.ScraperWorkerUrl);

    private void CacheImportResponse(string cacheKey, ImportProductFromUrlResponseDto result)
    {
        _memoryCache.Set(cacheKey, result, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ImportCacheDuration
        });
    }

    private static bool TryBuildClientSuppliedResponse(
        ImportProductFromUrlRequestDto request,
        string platform,
        string? externalProductId,
        string? externalVariantId,
        out ImportProductFromUrlResponseDto result)
    {
        result = null!;

        if (request.RawPayload is { ValueKind: not JsonValueKind.Null and not JsonValueKind.Undefined } jsonPayload)
        {
            var rawJsonText = jsonPayload.GetRawText();
            if (Encoding.UTF8.GetByteCount(rawJsonText) > MaxJsonBytes)
                throw new ArgumentException("حجم JSON ارسالی بیش از سقف مجاز (۸ مگابایت) است.");

            var cloned = jsonPayload.Clone();
            var normalized = DigikalaPayloadExtractor.ExtractFromWorkerOrDigikalaJson(
                cloned,
                externalProductId,
                externalVariantId);

            result = new ImportProductFromUrlResponseDto
            {
                Platform = platform,
                ContentType = "application/json",
                RawPayload = cloned,
                ExternalProductId = externalProductId,
                ExternalVariantId = externalVariantId,
                FetchStrategy = StrategyClientPayload,
                NormalizedProduct = normalized
            };
            return true;
        }

        if (!string.IsNullOrWhiteSpace(request.RawHtml))
        {
            var trimmedHtml = request.RawHtml.Trim();
            var rawBytes = Encoding.UTF8.GetBytes(trimmedHtml);
            if (rawBytes.Length > MaxHtmlBytes)
                throw new ArgumentException("حجم محتوای ارسالی بیش از سقف مجاز (۵ مگابایت) است.");

            if (platform == "digikala" &&
                DigikalaPayloadExtractor.TryExtractFromHtml(
                    trimmedHtml,
                    externalProductId,
                    externalVariantId,
                    out var extractedStrategy,
                    out var extractedPayload,
                    out var extractedProduct))
            {
                result = new ImportProductFromUrlResponseDto
                {
                    Platform = platform,
                    ContentType = "application/json",
                    RawPayload = extractedPayload,
                    ExternalProductId = externalProductId,
                    ExternalVariantId = externalVariantId,
                    FetchStrategy = extractedStrategy,
                    NormalizedProduct = extractedProduct
                };
                return true;
            }

            var (contentType, payload) = ParseFetchedPayload(
                platform,
                new SafeExternalHttpResponse(HttpStatusCode.OK, "text/html", rawBytes, new Uri("https://client-supplied.invalid/")));

            result = new ImportProductFromUrlResponseDto
            {
                Platform = platform,
                ContentType = contentType,
                RawPayload = payload,
                ExternalProductId = externalProductId,
                ExternalVariantId = externalVariantId,
                FetchStrategy = StrategyClientHtml
            };
            return true;
        }

        return false;
    }

    public async Task<SavedImageResult> UploadMediaFromUrlAsync(
        UploadMediaFromUrlRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var (saved, _) = await UploadSingleMediaInternalAsync(
            request.ImageUrl,
            request.EntityType,
            request.Folder,
            cancellationToken);
        return saved;
    }

    public async Task<UploadMediaBatchFromUrlsResponseDto> UploadMediaBatchFromUrlsAsync(
        UploadMediaBatchFromUrlsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedRequests = FlattenBatchRequests(request);
        if (normalizedRequests.Count == 0)
            throw new ArgumentException("حداقل یک آدرس تصویر الزامی است.");

        if (normalizedRequests.Count > MaxBatchImageCount)
        {
            throw new ArgumentException(
                $"تعداد تصاویر ارسالی در هر دسته نباید بیشتر از {MaxBatchImageCount} مورد باشد.");
        }

        // Validate target folder/entity options upfront so bad targets fail fast with 400
        foreach (var item in normalizedRequests)
            _ = ResolveRemoteMediaTarget(item.EntityType, item.Folder);

        using var semaphore = new SemaphoreSlim(MaxBatchImageConcurrency, MaxBatchImageConcurrency);
        var inFlight = new ConcurrentDictionary<string, Task<BatchDownloadOutcome>>(StringComparer.OrdinalIgnoreCase);

        var itemTasks = normalizedRequests.Select(async item =>
        {
            var cleanedUrl = DigikalaPayloadExtractor.CleanDigikalaImageUrl(item.ImageUrl);
            var dedupeKey = $"{item.EntityType.Trim().ToLowerInvariant()}|{item.Folder.Trim().ToLowerInvariant()}|{cleanedUrl}";

            var outcomeTask = inFlight.GetOrAdd(dedupeKey, _ => ExecuteBoundedDownloadAsync(item, cleanedUrl, semaphore, cancellationToken));
            var outcome = await outcomeTask;

            return new UploadMediaBatchFromUrlItemResultDto
            {
                SourceUrl = item.ImageUrl,
                CleanedUrl = outcome.CleanedUrl,
                Success = outcome.Success,
                Url = outcome.Saved?.Url,
                ThumbUrl = outcome.Saved?.ThumbUrl,
                Error = outcome.Error
            };
        });

        var results = await Task.WhenAll(itemTasks);
        var succeeded = results.Count(r => r.Success);

        return new UploadMediaBatchFromUrlsResponseDto
        {
            TotalCount = results.Length,
            SucceededCount = succeeded,
            FailedCount = results.Length - succeeded,
            Items = results
        };
    }

    private async Task<BatchDownloadOutcome> ExecuteBoundedDownloadAsync(
        UploadMediaFromUrlRequestDto item,
        string cleanedUrl,
        SemaphoreSlim semaphore,
        CancellationToken cancellationToken)
    {
        await semaphore.WaitAsync(cancellationToken);
        try
        {
            var (saved, effectiveCleanedUrl) = await UploadSingleMediaInternalAsync(
                item.ImageUrl,
                item.EntityType,
                item.Folder,
                cancellationToken);
            return new BatchDownloadOutcome(true, effectiveCleanedUrl, saved, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new BatchDownloadOutcome(false, cleanedUrl, null, "درخواست دانلود تصویر با وقفه زمانی (Timeout) مواجه شد.");
        }
        catch (Exception ex) when (ex is SsrfValidationException or ArgumentException or HttpRequestException or TimeoutException)
        {
            _logger?.LogWarning(ex, "Batch image ingestion failed for URL {ImageUrl}.", item.ImageUrl);
            return new BatchDownloadOutcome(false, cleanedUrl, null, ex.Message);
        }
        finally
        {
            semaphore.Release();
        }
    }

    private async Task<(SavedImageResult Saved, string CleanedUrl)> UploadSingleMediaInternalAsync(
        string rawImageUrl,
        string? entityType,
        string? folder,
        CancellationToken cancellationToken)
    {
        var originalUri = SafeExternalUrlValidator.ValidateUrl(rawImageUrl);
        var cleanedUrl = DigikalaPayloadExtractor.CleanDigikalaImageUrl(originalUri.AbsoluteUri);
        var downloadUri = string.Equals(cleanedUrl, originalUri.AbsoluteUri, StringComparison.Ordinal)
            ? originalUri
            : SafeExternalUrlValidator.ValidateUrl(cleanedUrl);

        var (subFolder, prefix, saveOptions) = ResolveRemoteMediaTarget(entityType, folder);
        var extraHeaders = SafeExternalHttpClient.IsDigikalaHost(downloadUri.DnsSafeHost)
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Referer"] = "https://www.digikala.com/"
            }
            : null;

        const string imageAccept = "image/webp,image/avif,image/apng,image/*,*/*;q=0.8";
        SafeExternalHttpResponse response;
        try
        {
            response = extraHeaders is null
                ? await _externalHttpClient.GetAsync(downloadUri, MaxImageBytes, imageAccept, cancellationToken)
                : await _externalHttpClient.GetAsync(downloadUri, MaxImageBytes, imageAccept, extraHeaders, cancellationToken);
        }
        catch (HttpRequestException ex) when (
            ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest &&
            !string.Equals(downloadUri.AbsoluteUri, originalUri.AbsoluteUri, StringComparison.Ordinal))
        {
            // Fallback to the original OSS-parameterized URL if a specific CDN path rejects the stripped URL
            response = extraHeaders is null
                ? await _externalHttpClient.GetAsync(originalUri, MaxImageBytes, imageAccept, cancellationToken)
                : await _externalHttpClient.GetAsync(originalUri, MaxImageBytes, imageAccept, extraHeaders, cancellationToken);
        }

        if (response.BodyBytes.Length == 0)
            throw new ArgumentException("فایل تصویر دریافت‌شده از آدرس خارجی خالی است.");

        ValidateImageContentTypeHeader(response.ContentType);
        var verifiedMimeType = DetectAllowedRemoteImageFormat(response.BodyBytes);

        var saved = await _imageHelper.SaveImageBytesAsync(
            response.BodyBytes,
            verifiedMimeType,
            subFolder,
            prefix,
            saveOptions);

        return (saved, downloadUri.AbsoluteUri);
    }

    private static List<UploadMediaFromUrlRequestDto> FlattenBatchRequests(UploadMediaBatchFromUrlsRequestDto request)
    {
        var items = new List<UploadMediaFromUrlRequestDto>();
        if (request.Items is { Count: > 0 })
        {
            foreach (var item in request.Items)
            {
                if (item is not null && !string.IsNullOrWhiteSpace(item.ImageUrl))
                {
                    items.Add(new UploadMediaFromUrlRequestDto
                    {
                        ImageUrl = item.ImageUrl.Trim(),
                        EntityType = string.IsNullOrWhiteSpace(item.EntityType) ? request.EntityType : item.EntityType,
                        Folder = string.IsNullOrWhiteSpace(item.Folder) ? request.Folder : item.Folder
                    });
                }
            }
        }

        IEnumerable<string> flatUrls = Enumerable.Empty<string>();
        if (request.ImageUrls is { Count: > 0 })
            flatUrls = flatUrls.Concat(request.ImageUrls);
        if (request.Urls is { Count: > 0 })
            flatUrls = flatUrls.Concat(request.Urls);

        foreach (var rawUrl in flatUrls)
        {
            if (!string.IsNullOrWhiteSpace(rawUrl))
            {
                items.Add(new UploadMediaFromUrlRequestDto
                {
                    ImageUrl = rawUrl.Trim(),
                    EntityType = request.EntityType,
                    Folder = request.Folder
                });
            }
        }

        return items;
    }

    public string BuildCacheKey(string normalizedUrl)
    {
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes((normalizedUrl ?? string.Empty).Trim()));
        return $"catalog:url-import:{Convert.ToHexString(hashBytes).ToLowerInvariant()}";
    }

    public static string DetectAllowedRemoteImageFormat(ReadOnlySpan<byte> bytes)
    {
        // JPEG: FF D8 FF
        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF &&
            bytes[1] == 0xD8 &&
            bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 &&
            bytes[1] == 0x50 &&
            bytes[2] == 0x4E &&
            bytes[3] == 0x47 &&
            bytes[4] == 0x0D &&
            bytes[5] == 0x0A &&
            bytes[6] == 0x1A &&
            bytes[7] == 0x0A)
        {
            return "image/png";
        }

        // GIF: GIF87a / GIF89a
        if (bytes.Length >= 6 &&
            bytes[0] == (byte)'G' &&
            bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' &&
            bytes[3] == (byte)'8' &&
            (bytes[4] == (byte)'7' || bytes[4] == (byte)'9') &&
            bytes[5] == (byte)'a')
        {
            return "image/gif";
        }

        // WebP: RIFF....WEBP
        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' &&
            bytes[1] == (byte)'I' &&
            bytes[2] == (byte)'F' &&
            bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' &&
            bytes[9] == (byte)'E' &&
            bytes[10] == (byte)'B' &&
            bytes[11] == (byte)'P')
        {
            return "image/webp";
        }

        // AVIF: ISO-BMFF ftyp box with major or compatible brand 'avif' or 'avis'
        if (IsAvifMagicBytes(bytes))
        {
            return "image/avif";
        }

        throw new ArgumentException(
            "فرمت باینری تصویر پشتیبانی نمی‌شود. فقط فرمت‌های JPEG، PNG، WebP، AVIF و GIF مجاز هستند.");
    }

    private static bool IsAvifMagicBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12)
            return false;

        if (bytes[4] != (byte)'f' || bytes[5] != (byte)'t' || bytes[6] != (byte)'y' || bytes[7] != (byte)'p')
            return false;

        var boxSize = BinaryPrimitives.ReadUInt32BigEndian(bytes[..4]);
        var inspectEnd = boxSize >= 16 && boxSize <= bytes.Length
            ? (int)Math.Min(boxSize, 64u)
            : Math.Min(bytes.Length, 32);

        if (MatchesAvifBrand(bytes.Slice(8, 4)))
            return true;

        for (var offset = 16; offset + 4 <= inspectEnd; offset += 4)
        {
            if (MatchesAvifBrand(bytes.Slice(offset, 4)))
                return true;
        }

        return false;
    }

    private static bool MatchesAvifBrand(ReadOnlySpan<byte> brand) =>
        brand.Length == 4 &&
        brand[0] == (byte)'a' &&
        brand[1] == (byte)'v' &&
        brand[2] == (byte)'i' &&
        (brand[3] == (byte)'f' || brand[3] == (byte)'s');

    private static void ValidateImageContentTypeHeader(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            return;

        var normalized = contentType.Trim().ToLowerInvariant();
        if (normalized == "image/svg+xml" ||
            normalized.StartsWith("text/", StringComparison.Ordinal) ||
            normalized is "application/json" or "application/javascript" or "application/xml" or "application/xhtml+xml")
        {
            throw new ArgumentException($"نوع محتوای بازگشتی '{normalized}' یک تصویر رستر مجاز نیست.");
        }
    }

    private static (string SubFolder, string Prefix, ImageSaveOptions Options) ResolveRemoteMediaTarget(
        string? entityType,
        string? folder)
    {
        var normalizedEntity = entityType?.Trim().ToLowerInvariant() ?? "product";
        var normalizedFolder = folder?.Trim().Replace('\\', '/').Trim('/').ToLowerInvariant() ?? string.Empty;

        if (!string.IsNullOrEmpty(normalizedFolder) &&
            normalizedFolder is not (
                "product" or "products" or "images/products" or
                "products/introduction" or "images/products/introduction" or
                "brand" or "brands" or "images/brands" or
                "category" or "categories" or "images/categories" or
                "banner" or "banners" or "images/banners"))
        {
            throw new ArgumentException("مسیر پوشه ذخیره‌سازی رسانه مجاز نیست.");
        }

        if (normalizedEntity is "product-introduction" or "introduction" ||
            normalizedFolder is "products/introduction" or "images/products/introduction")
        {
            return (
                "images/products/introduction",
                "product-introduction",
                new ImageSaveOptions(MaxWidth: 1200, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        if (normalizedEntity is "brand" or "brands" ||
            normalizedFolder is "brand" or "brands" or "images/brands")
        {
            return (
                "images/brands",
                "brand",
                new ImageSaveOptions(MaxWidth: 400, MaxHeight: 400, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        if (normalizedEntity is "category" or "categories" ||
            normalizedFolder is "category" or "categories" or "images/categories")
        {
            return (
                "images/categories",
                "category",
                new ImageSaveOptions(MaxWidth: 400, MaxHeight: 400, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        if (normalizedEntity is "banner" or "banners" or "banner-desktop" or "banner-mobile" ||
            normalizedFolder is "banner" or "banners" or "images/banners")
        {
            var maxW = normalizedEntity == "banner-mobile" ? 900 : 1600;
            var maxH = normalizedEntity == "banner-mobile" ? 900 : 1200;
            return (
                "images/banners",
                normalizedEntity == "banner-mobile" ? "banner-mobile" : "banner",
                new ImageSaveOptions(MaxWidth: maxW, MaxHeight: maxH, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        if (normalizedEntity is "product" or "products" or "")
        {
            return (
                "images/products",
                "product",
                new ImageSaveOptions(MaxWidth: 1200, MaxHeight: 1200, GenerateThumbnail: true, ThumbnailMaxSize: 300, Quality: 82f));
        }

        throw new ArgumentException($"نوع موجودیت رسانه '{entityType}' مجاز نیست.");
    }

    private static string ResolvePlatform(string? requestedPlatform, Uri uri)
    {
        if (!string.IsNullOrWhiteSpace(requestedPlatform))
        {
            var candidate = requestedPlatform.Trim().ToLowerInvariant();
            if (!AllowedPlatforms.Contains(candidate))
                throw new ArgumentException($"پلتفرم '{requestedPlatform}' پشتیبانی نمی‌شود.");

            if (candidate != "generic")
                return candidate;
        }

        var host = uri.DnsSafeHost.ToLowerInvariant();
        if (host == "digikala.com" || host.EndsWith(".digikala.com", StringComparison.Ordinal))
            return "digikala";
        if (host == "torob.com" || host.EndsWith(".torob.com", StringComparison.Ordinal))
            return "torob";
        if (host == "basalam.com" || host.EndsWith(".basalam.com", StringComparison.Ordinal))
            return "basalam";
        if (host == "tecnolife.ir" || host.EndsWith(".tecnolife.ir", StringComparison.Ordinal) ||
            host == "tecnolife.com" || host.EndsWith(".tecnolife.com", StringComparison.Ordinal))
            return "tecnolife";

        return "generic";
    }

    private static string? ResolveExternalProductId(string platform, string? explicitId, Uri sourceUri)
    {
        if (!string.IsNullOrWhiteSpace(explicitId))
        {
            var cleaned = explicitId.Trim();
            if (cleaned.StartsWith("dkp-", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned[4..];

            if (platform == "digikala")
            {
                if (!DigitsOnlyRegex.IsMatch(cleaned))
                    throw new ArgumentException("شناسه محصول دیجی‌کالا باید صرفاً عددی باشد.");
                return cleaned;
            }

            return cleaned;
        }

        if (platform == "digikala")
        {
            var match = DigikalaProductIdRegex.Match(Uri.UnescapeDataString(sourceUri.AbsolutePath));
            if (match.Success)
                return match.Groups["id"].Value;

            var queryProductId = TryExtractQueryParam(sourceUri, "product_id");
            if (!string.IsNullOrWhiteSpace(queryProductId))
            {
                var cleanedQueryId = queryProductId.StartsWith("dkp-", StringComparison.OrdinalIgnoreCase)
                    ? queryProductId[4..]
                    : queryProductId;
                if (DigitsOnlyRegex.IsMatch(cleanedQueryId))
                    return cleanedQueryId;
            }
        }

        return null;
    }

    private static string? TryExtractQueryParam(Uri uri, string key)
    {
        if (string.IsNullOrWhiteSpace(uri.Query))
            return null;

        var query = uri.Query.TrimStart('?');
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && string.Equals(Uri.UnescapeDataString(kv[0]), key, StringComparison.OrdinalIgnoreCase))
            {
                var val = Uri.UnescapeDataString(kv[1]).Trim();
                return string.IsNullOrEmpty(val) ? null : val;
            }
        }

        return null;
    }

    private static (string ContentType, object Payload) ParseFetchedPayload(
        string platform,
        SafeExternalHttpResponse response)
    {
        var isJsonHeader = response.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase);
        var looksLikeJson = response.BodyBytes.Length > 0 && FirstNonWhitespaceByte(response.BodyBytes) is (byte)'{' or (byte)'[';

        if (isJsonHeader || (platform == "digikala" && looksLikeJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(response.BodyBytes);
                return ("application/json", doc.RootElement.Clone());
            }
            catch (JsonException) when (!isJsonHeader)
            {
                // Fall back to HTML/text decoding when content wasn't actually JSON
            }
            catch (JsonException ex)
            {
                throw new HttpRequestException("پاسخ JSON دریافتی از سرور مقصد معتبر نیست.", ex);
            }
        }

        var text = DecodeUtf8WithoutBom(response.BodyBytes);
        var effectiveContentType = string.IsNullOrWhiteSpace(response.ContentType)
            ? "text/html"
            : response.ContentType;

        return (effectiveContentType, text);
    }

    private static async Task<byte[]> ReadContentWithLimitAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var memory = new MemoryStream(
            content.Headers.ContentLength is > 0 and var len && len <= maxBytes
                ? (int)len
                : Math.Min(maxBytes, 64 * 1024));

        var buffer = new byte[16 * 1024];
        var totalRead = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                break;

            totalRead += read;
            if (totalRead > maxBytes)
            {
                throw new ArgumentException(
                    $"حجم پاسخ دریافتی بیش از سقف مجاز ({maxBytes / (1024.0 * 1024.0):F0} مگابایت) است.");
            }

            memory.Write(buffer, 0, read);
        }

        return memory.ToArray();
    }

    private static byte FirstNonWhitespaceByte(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            if (b is 0xEF && i + 2 < bytes.Length && bytes[i + 1] == 0xBB && bytes[i + 2] == 0xBF)
            {
                i += 2;
                continue;
            }

            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
                return b;
        }

        return 0;
    }

    private static string DecodeUtf8WithoutBom(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        return Encoding.UTF8.GetString(bytes);
    }

    private static Uri StripFragment(Uri uri)
    {
        var builder = new UriBuilder(uri) { Fragment = string.Empty };
        return builder.Uri;
    }

    private static string NormalizeUrlForCacheKey(Uri uri)
    {
        var builder = new UriBuilder(uri)
        {
            Scheme = uri.Scheme.ToLowerInvariant(),
            Host = uri.DnsSafeHost.ToLowerInvariant(),
            Fragment = string.Empty
        };

        if ((builder.Scheme == "http" && builder.Port == 80) ||
            (builder.Scheme == "https" && builder.Port == 443))
        {
            builder.Port = -1;
        }

        return builder.Uri.AbsoluteUri;
    }

    private static string ToPersianDigits(int value)
    {
        var s = value.ToString(CultureInfo.InvariantCulture);
        var chars = new char[s.Length];
        for (var i = 0; i < s.Length; i++)
        {
            chars[i] = s[i] is >= '0' and <= '9'
                ? (char)('۰' + (s[i] - '0'))
                : s[i];
        }

        return new string(chars);
    }

    private sealed record BatchDownloadOutcome(
        bool Success,
        string CleanedUrl,
        SavedImageResult? Saved,
        string? Error);

    private sealed class StrategyAttemptTracker
    {
        private readonly List<string> _attemptedStrategies = new();
        private readonly List<string> _traceEntries = new();

        public string? LastHost { get; private set; }
        public HttpStatusCode? LastStatusCode { get; private set; }
        public bool LastWasTimeout { get; private set; }
        public bool IsHardNotFound { get; private set; }

        public void RecordFailure(
            string strategy,
            string host,
            HttpStatusCode? statusCode,
            bool isTimeout,
            string detail,
            bool isHardNotFound = false,
            bool preserveExistingStatusIfSet = false)
        {
            if (!_attemptedStrategies.Contains(strategy, StringComparer.Ordinal))
                _attemptedStrategies.Add(strategy);

            _traceEntries.Add($"{strategy} ({host} -> {detail})");

            if (isHardNotFound)
                IsHardNotFound = true;

            if (!preserveExistingStatusIfSet || !LastStatusCode.HasValue)
            {
                LastHost = host;
                LastStatusCode = statusCode;
                LastWasTimeout = isTimeout;
            }
            else if (!string.IsNullOrWhiteSpace(host) && string.IsNullOrWhiteSpace(LastHost))
            {
                LastHost = host;
            }
        }

        public ProductUrlImportException BuildException()
        {
            var host = string.IsNullOrWhiteSpace(LastHost) ? "upstream" : LastHost!;
            var status = LastStatusCode;

            string message;
            if (status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            {
                var codePersian = ToPersianDigits((int)status.Value);
                message =
                    $"سایت مقصد ({host}) دسترسی خودکار از سمت سرور را محدود کرده است (کد {codePersian}). لطفاً از ارسال مستقیم JSON/HTML صفحه محصول یا ثبت دستی استفاده کنید.";
            }
            else if (status is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                var codePersian = ToPersianDigits((int)status.Value);
                message = $"محصول یا صفحه مورد نظر در سایت مقصد ({host}) یافت نشد (کد {codePersian}).";
            }
            else if (status == HttpStatusCode.TooManyRequests)
            {
                message =
                    $"سایت مقصد ({host}) به‌دلیل محدودیت نرخ درخواست پاسخ نداد (کد ۴۲۹). لطفاً کمی بعد دوباره تلاش کنید.";
            }
            else if (LastWasTimeout || status == HttpStatusCode.GatewayTimeout)
            {
                message =
                    $"درخواست واکشی از سایت مقصد ({host}) با وقفه زمانی (Timeout) مواجه شد. لطفاً دوباره تلاش کنید یا از ثبت دستی استفاده نمایید.";
            }
            else if (status.HasValue)
            {
                var codePersian = ToPersianDigits((int)status.Value);
                message =
                    $"واکشی اطلاعات محصول از سایت مقصد ({host}) ناموفق بود (کد {codePersian}). لطفاً از ارسال مستقیم JSON/HTML یا ثبت دستی استفاده کنید.";
            }
            else
            {
                message =
                    $"امکان برقراری ارتباط با سایت مقصد ({host}) وجود نداشت. لطفاً از ارسال مستقیم JSON/HTML یا ثبت دستی استفاده کنید.";
            }

            var statusSummary = status.HasValue
                ? $"UpstreamStatus={(int)status.Value} ({status.Value})"
                : "UpstreamStatus=Unavailable";
            var details = $"{statusSummary}; Attempts={string.Join("; ", _traceEntries)}";

            return new ProductUrlImportException(
                message,
                status,
                host,
                _attemptedStrategies.ToArray(),
                canUseManualFallback: true,
                diagnosticDetails: details,
                isTimeout: LastWasTimeout);
        }
    }
}
