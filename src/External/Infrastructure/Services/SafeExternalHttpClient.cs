using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Application.Common;
using Application.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

/// <summary>
/// SSRF-hardened external HTTP client that validates URLs, resolves and pins public DNS IPs inside
/// SocketsHttpHandler.ConnectCallback for direct connections (preventing TOCTOU DNS rebinding),
/// optionally routes through a configured HTTP/HTTPS/SOCKS5 egress proxy while still validating
/// target and redirect URLs against SafeExternalUrlValidator, attaches browser-grade headers for
/// Digikala requests, retries transient 429/502/503/504/timeout failures with exponential backoff,
/// and aborts streaming downloads exceeding maxResponseBytes.
/// </summary>
public sealed class SafeExternalHttpClient : ISafeExternalHttpClient
{
    public const string HttpClientName = "SafeExternalImportClient";
    public const int MaxAutomaticRedirects = 3;
    public const int DefaultBufferCapBytes = 8 * 1024 * 1024;
    public const int DefaultTimeoutSeconds = 15;
    public const int DefaultRetryCount = 2;

    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const string DefaultSecChUa =
        "\"Google Chrome\";v=\"131\", \"Chromium\";v=\"131\", \"Not_A Brand\";v=\"24\"";

    private static readonly IReadOnlyDictionary<string, string> DigikalaBrowserHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Origin"] = "https://www.digikala.com",
            ["Referer"] = "https://www.digikala.com/",
            ["Sec-Fetch-Site"] = "same-site",
            ["Sec-Fetch-Mode"] = "cors",
            ["Sec-Fetch-Dest"] = "empty",
            ["sec-ch-ua"] = DefaultSecChUa,
            ["sec-ch-ua-mobile"] = "?0",
            ["sec-ch-ua-platform"] = "\"Windows\"",
            ["x-web-client"] = "desktop"
        };

    private readonly HttpClient _httpClient;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;
    private readonly CatalogImportOptions _options;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly ILogger<SafeExternalHttpClient>? _logger;
    private readonly bool _useProxy;

    public SafeExternalHttpClient(
        HttpClient httpClient,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null,
        IOptions<CatalogImportOptions>? options = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        ILogger<SafeExternalHttpClient>? logger = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _dnsResolver = dnsResolver ?? Dns.GetHostAddressesAsync;
        _options = options?.Value ?? new CatalogImportOptions();
        _delayAsync = delayAsync ?? Task.Delay;
        _logger = logger;
        _useProxy = !string.IsNullOrWhiteSpace(_options.ProxyUrl);
    }

    public static SocketsHttpHandler CreateSocketsHttpHandler(CatalogImportOptions? options = null)
    {
        var proxy = CreateWebProxy(options);
        var timeoutSeconds = options?.TimeoutSeconds > 0
            ? Math.Clamp(options.TimeoutSeconds, 3, 120)
            : DefaultTimeoutSeconds;

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // Handled manually so every redirect Location is SSRF-validated
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds / 2, 4, 15)),
            UseCookies = false
        };

        if (proxy is not null)
        {
            // When routing through an explicit egress proxy (e.g. Iranian ISP/residential HTTP or SOCKS5 proxy),
            // let SocketsHttpHandler connect to the proxy endpoint while GetAsync still validates target/redirect URLs.
            handler.UseProxy = true;
            handler.Proxy = proxy;
        }
        else
        {
            handler.UseProxy = false;
            handler.ConnectCallback = ConnectToValidatedPublicIpAsync;
        }

        return handler;
    }

    public static IWebProxy? CreateWebProxy(CatalogImportOptions? options)
    {
        if (options is null || string.IsNullOrWhiteSpace(options.ProxyUrl))
            return null;

        var trimmed = options.ProxyUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var proxyUri))
            throw new InvalidOperationException("تنظیم CatalogImport:ProxyUrl معتبر نیست.");

        var scheme = proxyUri.Scheme.ToLowerInvariant();
        if (scheme is not ("http" or "https" or "socks4" or "socks4a" or "socks5"))
        {
            throw new InvalidOperationException(
                $"پروتکل پراکسی '{proxyUri.Scheme}' پشتیبانی نمی‌شود. پروتکل‌های مجاز: http, https, socks4, socks4a, socks5.");
        }

        var cleanBuilder = new UriBuilder(proxyUri)
        {
            UserName = string.Empty,
            Password = string.Empty
        };

        var webProxy = new WebProxy(cleanBuilder.Uri)
        {
            BypassProxyOnLocal = false
        };

        if (!string.IsNullOrWhiteSpace(options.ProxyUsername))
        {
            webProxy.Credentials = new NetworkCredential(
                options.ProxyUsername.Trim(),
                options.ProxyPassword ?? string.Empty);
        }
        else if (!string.IsNullOrEmpty(proxyUri.UserInfo))
        {
            var parts = proxyUri.UserInfo.Split(':', 2);
            var user = Uri.UnescapeDataString(parts[0]);
            var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
            webProxy.Credentials = new NetworkCredential(user, pass);
        }

        return webProxy;
    }

    public static void ConfigureClient(HttpClient client, CatalogImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);

        var timeoutSeconds = options?.TimeoutSeconds > 0
            ? Math.Clamp(options.TimeoutSeconds, 3, 120)
            : DefaultTimeoutSeconds;

        client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        client.MaxResponseContentBufferSize = DefaultBufferCapBytes;
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "fa-IR,fa;q=0.9,en;q=0.8");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
    }

    public static bool IsDigikalaHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        var normalized = host.Trim().TrimEnd('.').ToLowerInvariant();
        return normalized == "digikala.com" ||
               normalized.EndsWith(".digikala.com", StringComparison.Ordinal);
    }

    public Task<SafeExternalHttpResponse> GetAsync(
        Uri targetUri,
        int maxResponseBytes,
        string acceptHeader,
        CancellationToken cancellationToken = default) =>
        GetAsync(targetUri, maxResponseBytes, acceptHeader, extraHeaders: null, cancellationToken);

    public async Task<SafeExternalHttpResponse> GetAsync(
        Uri targetUri,
        int maxResponseBytes,
        string acceptHeader,
        Dictionary<string, string>? extraHeaders,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetUri);
        if (maxResponseBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxResponseBytes));

        var initialValidatedUri = SafeExternalUrlValidator.ValidateUrl(targetUri.OriginalString);
        var maxRetries = Math.Clamp(_options.RetryCount, 0, 5);

        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            TimeSpan? retryDelay = null;
            try
            {
                return await ExecuteSingleAttemptAsync(
                    initialValidatedUri,
                    maxResponseBytes,
                    acceptHeader,
                    extraHeaders,
                    cancellationToken);
            }
            catch (TransientHttpRetryException ex) when (attempt < maxRetries)
            {
                retryDelay = ex.SuggestedDelay ?? ComputeExponentialBackoff(attempt);
                _logger?.LogWarning(
                    ex.InnerException,
                    "Transient upstream failure ({Reason}) for {TargetUri} on attempt {Attempt}/{MaxAttempts}. Retrying in {DelayMs}ms.",
                    ex.Message,
                    initialValidatedUri,
                    attempt + 1,
                    maxRetries + 1,
                    (int)retryDelay.Value.TotalMilliseconds);
            }
            catch (TransientHttpRetryException ex)
            {
                throw ex.InnerException!;
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && attempt < maxRetries)
            {
                retryDelay = ComputeExponentialBackoff(attempt);
                _logger?.LogWarning(
                    ex,
                    "Request timed out for {TargetUri} on attempt {Attempt}/{MaxAttempts}. Retrying in {DelayMs}ms.",
                    initialValidatedUri,
                    attempt + 1,
                    maxRetries + 1,
                    (int)retryDelay.Value.TotalMilliseconds);
            }
            catch (TimeoutException ex) when (attempt < maxRetries)
            {
                retryDelay = ComputeExponentialBackoff(attempt);
                _logger?.LogWarning(
                    ex,
                    "Request timed out for {TargetUri} on attempt {Attempt}/{MaxAttempts}. Retrying in {DelayMs}ms.",
                    initialValidatedUri,
                    attempt + 1,
                    maxRetries + 1,
                    (int)retryDelay.Value.TotalMilliseconds);
            }
            catch (HttpRequestException ex) when (IsTransientNetworkException(ex) && attempt < maxRetries)
            {
                retryDelay = ComputeExponentialBackoff(attempt);
                _logger?.LogWarning(
                    ex,
                    "Transient network error for {TargetUri} on attempt {Attempt}/{MaxAttempts}. Retrying in {DelayMs}ms.",
                    initialValidatedUri,
                    attempt + 1,
                    maxRetries + 1,
                    (int)retryDelay.Value.TotalMilliseconds);
            }

            if (retryDelay.HasValue)
            {
                await _delayAsync(retryDelay.Value, cancellationToken);
            }
        }

        throw new HttpRequestException("درخواست خارجی پس از تلاش‌های مجدد با خطا مواجه شد.");
    }

    private async Task<SafeExternalHttpResponse> ExecuteSingleAttemptAsync(
        Uri initialValidatedUri,
        int maxResponseBytes,
        string acceptHeader,
        Dictionary<string, string>? extraHeaders,
        CancellationToken cancellationToken)
    {
        var currentUri = initialValidatedUri;

        for (var hop = 0; hop <= MaxAutomaticRedirects; hop++)
        {
            await EnsureHostResolvesToPublicIpsAsync(currentUri, cancellationToken);

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri)
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher
            };
            ApplyRequestHeaders(request, currentUri, acceptHeader, extraHeaders);

            using var response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (IsRedirectStatus(response.StatusCode))
            {
                if (hop == MaxAutomaticRedirects)
                    throw new ArgumentException("تعداد تغییر مسیرهای (Redirect) لینک بیش از حد مجاز (۳ بار) است.");

                var location = response.Headers.Location;
                if (location is null)
                    throw new ArgumentException("پاسخ تغییر مسیر (Redirect) فاقد آدرس مقصد است.");

                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                currentUri = SafeExternalUrlValidator.ValidateUrl(nextUri.ToString());
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var statusException = new HttpRequestException(
                    $"سرور مقصد کد وضعیت ناموفق {(int)response.StatusCode} ({response.StatusCode}) برگرداند.",
                    null,
                    response.StatusCode);

                if (IsTransientStatusCode(response.StatusCode))
                {
                    var suggestedDelay = ExtractBoundedRetryAfter(response.Headers.RetryAfter);
                    throw new TransientHttpRetryException(
                        $"HTTP {(int)response.StatusCode}",
                        statusException,
                        suggestedDelay);
                }

                throw statusException;
            }

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > maxResponseBytes)
            {
                throw new ArgumentException(
                    $"حجم محتوای دریافتی ({contentLength.Value / (1024.0 * 1024.0):F1} مگابایت) بیش از سقف مجاز است.");
            }

            var bytes = await ReadContentWithLimitAsync(response.Content, maxResponseBytes, cancellationToken);
            var mediaType = response.Content.Headers.ContentType?.MediaType?.Trim().ToLowerInvariant() ?? string.Empty;

            return new SafeExternalHttpResponse(response.StatusCode, mediaType, bytes, currentUri);
        }

        throw new ArgumentException("تعداد تغییر مسیرهای (Redirect) لینک بیش از حد مجاز است.");
    }

    private static void ApplyRequestHeaders(
        HttpRequestMessage request,
        Uri currentUri,
        string acceptHeader,
        Dictionary<string, string>? extraHeaders)
    {
        if (!string.IsNullOrWhiteSpace(acceptHeader))
            request.Headers.TryAddWithoutValidation("Accept", acceptHeader);

        if (!request.Headers.Contains("Accept-Language"))
            request.Headers.TryAddWithoutValidation("Accept-Language", "fa-IR,fa;q=0.9,en;q=0.8");

        if (!request.Headers.Contains("User-Agent"))
            request.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);

        if (IsDigikalaHost(currentUri.DnsSafeHost))
        {
            foreach (var (headerName, headerValue) in DigikalaBrowserHeaders)
            {
                request.Headers.Remove(headerName);
                request.Headers.TryAddWithoutValidation(headerName, headerValue);
            }
        }

        if (extraHeaders is { Count: > 0 })
        {
            foreach (var (key, value) in extraHeaders)
            {
                if (string.IsNullOrWhiteSpace(key) || value is null)
                    continue;

                if (ContainsControlChars(key) || ContainsControlChars(value))
                    throw new ArgumentException($"هدر ارسالی '{key}' نامعتبر است.");

                request.Headers.Remove(key);
                request.Headers.TryAddWithoutValidation(key, value);
            }
        }
    }

    private static bool ContainsControlChars(string value)
    {
        foreach (var ch in value)
        {
            if (ch is '\r' or '\n' or '\0')
                return true;
        }

        return false;
    }

    private async Task EnsureHostResolvesToPublicIpsAsync(Uri uri, CancellationToken cancellationToken)
    {
        var host = uri.DnsSafeHost;
        if (IPAddress.TryParse(host, out var literalIp))
        {
            if (!SafeExternalUrlValidator.IsPublicIpAddress(literalIp))
                throw new SsrfValidationException("دسترسی به آدرس IP داخلی یا خصوصی مجاز نیست.");
            return;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await _dnsResolver(host, cancellationToken);
        }
        catch (SocketException ex)
        {
            if (_useProxy)
            {
                _logger?.LogDebug(
                    ex,
                    "Local DNS lookup failed for {Host} while proxy mode is active; deferring resolution to proxy.",
                    host);
                return;
            }

            throw new SsrfValidationException($"امکان شناسایی دامنه '{host}' وجود ندارد.", ex);
        }

        if (addresses == null || addresses.Length == 0)
        {
            if (_useProxy)
                return;

            throw new SsrfValidationException($"هیچ رکورد DNS معتبری برای دامنه '{host}' یافت نشد.");
        }

        foreach (var address in addresses)
        {
            if (!SafeExternalUrlValidator.IsPublicIpAddress(address))
                throw new SsrfValidationException("دامنه مورد نظر به آدرس IP داخلی یا غیرمجاز اشاره می‌کند.");
        }
    }

    private static async ValueTask<Stream> ConnectToValidatedPublicIpAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        if (port is not (80 or 443))
            throw new SsrfValidationException("پورت مقصد در اتصال خارجی مجاز نیست.");

        if (SafeExternalUrlValidator.IsBlockedHostname(host))
            throw new SsrfValidationException("اتصال به میزبان داخلی مجاز نیست.");

        var addresses = IPAddress.TryParse(host, out var literalIp)
            ? new[] { literalIp }
            : await Dns.GetHostAddressesAsync(host, cancellationToken);

        if (addresses.Length == 0)
            throw new SsrfValidationException($"هیچ آدرس IP برای '{host}' یافت نشد.");

        foreach (var addr in addresses)
        {
            if (!SafeExternalUrlValidator.IsPublicIpAddress(addr))
                throw new SsrfValidationException("اتصال به آدرس IP خصوصی یا رزروشده مسدود شد (SSRF Protection).");
        }

        Exception? lastError = null;
        foreach (var validatedAddress in addresses)
        {
            var socket = new Socket(validatedAddress.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                await socket.ConnectAsync(validatedAddress, port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                socket.Dispose();
            }
        }

        throw lastError ?? new HttpRequestException($"امکان برقراری اتصال به '{host}:{port}' وجود ندارد.");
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

    private static bool IsRedirectStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool IsTransientStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;

    private static bool IsTransientNetworkException(HttpRequestException ex) =>
        ex is not ProductUrlImportException &&
        (IsTransientStatusCode(ex.StatusCode ?? default) ||
         ex.InnerException is TimeoutException or SocketException or IOException);

    private static TimeSpan ComputeExponentialBackoff(int retryIndex)
    {
        var ms = 300.0 * Math.Pow(2, retryIndex);
        return TimeSpan.FromMilliseconds(Math.Min(ms, 5000.0));
    }

    private static TimeSpan? ExtractBoundedRetryAfter(RetryConditionHeaderValue? retryAfter)
    {
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
            return delta <= TimeSpan.FromSeconds(5) ? delta : TimeSpan.FromSeconds(5);

        if (retryAfter?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
                return wait <= TimeSpan.FromSeconds(5) ? wait : TimeSpan.FromSeconds(5);
        }

        return null;
    }

    private sealed class TransientHttpRetryException : Exception
    {
        public TimeSpan? SuggestedDelay { get; }

        public TransientHttpRetryException(string message, HttpRequestException inner, TimeSpan? suggestedDelay)
            : base(message, inner)
        {
            SuggestedDelay = suggestedDelay;
        }
    }
}
