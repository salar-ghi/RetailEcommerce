using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Application.Common;

namespace Infrastructure.Services;

/// <summary>
/// SSRF-hardened external HTTP client that validates URLs, resolves and pins public DNS IPs inside
/// SocketsHttpHandler.ConnectCallback (preventing TOCTOU DNS rebinding), re-validates every redirect
/// target (up to 3 hops), enforces a 12-second timeout, and aborts streaming downloads exceeding maxResponseBytes.
/// </summary>
public sealed class SafeExternalHttpClient : ISafeExternalHttpClient
{
    public const string HttpClientName = "SafeExternalImportClient";
    public const int MaxAutomaticRedirects = 3;
    public const int DefaultBufferCapBytes = 8 * 1024 * 1024;
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private readonly HttpClient _httpClient;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;

    public SafeExternalHttpClient(
        HttpClient httpClient,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _dnsResolver = dnsResolver ?? Dns.GetHostAddressesAsync;
    }

    public static SocketsHttpHandler CreateSocketsHttpHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false, // Handled manually so every redirect Location is SSRF-validated
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(6),
            UseCookies = false,
            UseProxy = false,
            ConnectCallback = ConnectToValidatedPublicIpAsync
        };
    }

    public static void ConfigureClient(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(12);
        client.MaxResponseContentBufferSize = DefaultBufferCapBytes;
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "fa-IR,fa;q=0.9,en;q=0.8");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", DefaultUserAgent);
    }

    public async Task<SafeExternalHttpResponse> GetAsync(
        Uri targetUri,
        int maxResponseBytes,
        string acceptHeader,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targetUri);
        if (maxResponseBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxResponseBytes));

        var currentUri = SafeExternalUrlValidator.ValidateUrl(targetUri.OriginalString);

        for (var hop = 0; hop <= MaxAutomaticRedirects; hop++)
        {
            await EnsureHostResolvesToPublicIpsAsync(currentUri, cancellationToken);

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            if (!string.IsNullOrWhiteSpace(acceptHeader))
                request.Headers.TryAddWithoutValidation("Accept", acceptHeader);
            if (!request.Headers.Contains("Accept-Language"))
                request.Headers.TryAddWithoutValidation("Accept-Language", "fa-IR,fa;q=0.9,en;q=0.8");
            if (!request.Headers.Contains("User-Agent"))
                request.Headers.TryAddWithoutValidation("User-Agent", DefaultUserAgent);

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
                throw new HttpRequestException(
                    $"سرور مقصد کد وضعیت ناموفق {(int)response.StatusCode} ({response.StatusCode}) برگرداند.",
                    null,
                    response.StatusCode);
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
            throw new SsrfValidationException($"امکان شناسایی دامنه '{host}' وجود ندارد.", ex);
        }

        if (addresses == null || addresses.Length == 0)
            throw new SsrfValidationException($"هیچ رکورد DNS معتبری برای دامنه '{host}' یافت نشد.");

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
}
