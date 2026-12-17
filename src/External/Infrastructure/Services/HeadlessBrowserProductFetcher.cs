using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Application.Common;
using Application.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

/// <summary>
/// Launches a local Chromium-based browser (Chrome or Microsoft Edge) in headless mode and drives it
/// via Chrome DevTools Protocol (CDP) over loopback WebSocket.
/// Passes real browser TLS/HTTP2 fingerprints and executes WAF JS challenges, then captures the
/// live Digikala v2 product XHR response, performs an in-origin fetch, or returns rendered HTML.
/// </summary>
public sealed class HeadlessBrowserProductFetcher : IBrowserProductFetcher
{
    private const string DefaultUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly Regex DevToolsListeningRegex = new(
        @"DevTools listening on (?<ws>ws://[^\s]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly SemaphoreSlim BrowserConcurrencyGate = new(2, 2);

    private static readonly HttpClient DevToolsDiscoveryClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromSeconds(5)
    };

    private readonly CatalogImportOptions _options;
    private readonly ILogger<HeadlessBrowserProductFetcher>? _logger;
    private readonly Func<string, bool> _fileExists;

    public HeadlessBrowserProductFetcher(
        IOptions<CatalogImportOptions>? options = null,
        ILogger<HeadlessBrowserProductFetcher>? logger = null,
        Func<string, bool>? fileExists = null)
    {
        _options = options?.Value ?? new CatalogImportOptions();
        _logger = logger;
        _fileExists = fileExists ?? File.Exists;
    }

    public bool IsAvailable =>
        _options.EnableHeadlessBrowserFallback &&
        !string.IsNullOrWhiteSpace(ResolveBrowserExecutablePath(_options, _fileExists));

    public static string? ResolveBrowserExecutablePath(
        CatalogImportOptions? options,
        Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;

        if (!string.IsNullOrWhiteSpace(options?.BrowserExecutablePath))
        {
            var configured = options.BrowserExecutablePath.Trim();
            if (exists(configured))
                return configured;
        }

        foreach (var candidate in GetCandidateBrowserPaths())
        {
            if (!string.IsNullOrWhiteSpace(candidate) && exists(candidate))
                return candidate;
        }

        return null;
    }

    public static IReadOnlyList<string> BuildBrowserArguments(
        string userDataDir,
        CatalogImportOptions? options,
        out string? proxyUsername,
        out string? proxyPassword)
    {
        proxyUsername = null;
        proxyPassword = null;

        var args = new List<string>
        {
            "--headless=new",
            "--remote-debugging-port=0",
            $"--user-data-dir={userDataDir}",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-background-networking",
            "--disable-default-apps",
            "--disable-extensions",
            "--disable-sync",
            "--disable-gpu",
            "--disable-blink-features=AutomationControlled",
            "--window-size=1366,768",
            "--lang=fa-IR",
            $"--user-agent={DefaultUserAgent}"
        };

        if (!OperatingSystem.IsWindows())
        {
            args.Add("--no-sandbox");
            args.Add("--disable-dev-shm-usage");
        }

        if (!string.IsNullOrWhiteSpace(options?.ProxyUrl) &&
            Uri.TryCreate(options.ProxyUrl.Trim(), UriKind.Absolute, out var proxyUri))
        {
            var cleanProxy = new UriBuilder(proxyUri)
            {
                UserName = string.Empty,
                Password = string.Empty
            };
            args.Add($"--proxy-server={cleanProxy.Uri.GetLeftPart(UriPartial.Authority)}");

            if (!string.IsNullOrWhiteSpace(options.ProxyUsername))
            {
                proxyUsername = options.ProxyUsername.Trim();
                proxyPassword = options.ProxyPassword ?? string.Empty;
            }
            else if (!string.IsNullOrEmpty(proxyUri.UserInfo))
            {
                var parts = proxyUri.UserInfo.Split(':', 2);
                proxyUsername = Uri.UnescapeDataString(parts[0]);
                proxyPassword = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
            }
        }

        args.Add("about:blank");
        return args;
    }

    public async Task<BrowserFetchResult> FetchDigikalaProductAsync(
        Uri pageUri,
        string externalProductId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pageUri);

        var validatedUri = SafeExternalUrlValidator.ValidateUrl(pageUri.OriginalString);
        if (!_options.EnableHeadlessBrowserFallback)
        {
            return new BrowserFetchResult(false, "text/plain", string.Empty, ErrorDetail: "headless browser fallback disabled");
        }

        var browserPath = ResolveBrowserExecutablePath(_options, _fileExists);
        if (string.IsNullOrWhiteSpace(browserPath))
        {
            return new BrowserFetchResult(false, "text/plain", string.Empty, ErrorDetail: "no local Chrome/Edge binary found");
        }

        await BrowserConcurrencyGate.WaitAsync(cancellationToken);
        var userDataDir = Path.Combine(Path.GetTempPath(), $"dk-cdp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(userDataDir);

        Process? process = null;
        try
        {
            var timeoutSeconds = _options.TimeoutSeconds > 0 ? Math.Clamp(_options.TimeoutSeconds, 15, 60) : 25;
            using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            overallCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

            var browserArgs = BuildBrowserArguments(userDataDir, _options, out var proxyUser, out var proxyPass);
            var psi = new ProcessStartInfo(browserPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            foreach (var arg in browserArgs)
                psi.ArgumentList.Add(arg);

            var wsReadyTcs = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data))
                    return;

                var match = DevToolsListeningRegex.Match(e.Data);
                if (match.Success && Uri.TryCreate(match.Groups["ws"].Value, UriKind.Absolute, out var wsUri))
                    wsReadyTcs.TrySetResult(wsUri);
            };
            process.Exited += (_, _) =>
                wsReadyTcs.TrySetException(new InvalidOperationException("Headless browser exited before CDP started."));

            if (!process.Start())
                return new BrowserFetchResult(false, "text/plain", string.Empty, ErrorDetail: "failed to start headless browser");

            process.BeginErrorReadLine();
            process.BeginOutputReadLine();

            var browserWsUri = await WaitForDevToolsEndpointAsync(userDataDir, wsReadyTcs.Task, overallCts.Token);
            var pageWsUri = await ResolvePageWebSocketUriAsync(browserWsUri.Port, overallCts.Token);

            using var session = new CdpSession(pageWsUri, proxyUser, proxyPass);
            await session.ConnectAsync(overallCts.Token);

            return await session.NavigateAndExtractDigikalaAsync(
                validatedUri,
                externalProductId,
                overallCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            _logger?.LogWarning(ex, "Headless browser CDP timed out for {PageUri}.", validatedUri);
            return new BrowserFetchResult(false, "text/plain", string.Empty, HttpStatusCode.GatewayTimeout, "headless browser timeout");
        }
        catch (Exception ex) when (ex is not SsrfValidationException)
        {
            _logger?.LogWarning(ex, "Headless browser CDP fallback failed for {PageUri}.", validatedUri);
            return new BrowserFetchResult(false, "text/plain", string.Empty, HttpStatusCode.BadGateway, ex.Message);
        }
        finally
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore process shutdown errors
                }

                process.Dispose();
            }

            TryDeleteDirectory(userDataDir);
            BrowserConcurrencyGate.Release();
        }
    }

    private static async Task<Uri> WaitForDevToolsEndpointAsync(
        string userDataDir,
        Task<Uri> stderrTask,
        CancellationToken cancellationToken)
    {
        var portFile = Path.Combine(userDataDir, "DevToolsActivePort");
        using var startupCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startupCts.CancelAfter(TimeSpan.FromSeconds(10));

        while (!startupCts.IsCancellationRequested)
        {
            if (stderrTask.IsCompletedSuccessfully)
                return await stderrTask;

            if (stderrTask.IsFaulted)
                await stderrTask;

            if (File.Exists(portFile))
            {
                try
                {
                    var lines = await File.ReadAllLinesAsync(portFile, startupCts.Token);
                    if (lines.Length >= 2 && int.TryParse(lines[0].Trim(), out var port) && port > 0)
                        return new Uri($"ws://127.0.0.1:{port}{lines[1].Trim()}");
                }
                catch (IOException)
                {
                    // File may still be written by Chrome
                }
            }

            await Task.Delay(50, startupCts.Token);
        }

        throw new TimeoutException("Headless browser CDP endpoint did not become ready in time.");
    }

    private static async Task<Uri> ResolvePageWebSocketUriAsync(int port, CancellationToken cancellationToken)
    {
        for (var i = 0; i < 10; i++)
        {
            var json = await DevToolsDiscoveryClient.GetStringAsync($"http://127.0.0.1:{port}/json/list", cancellationToken);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var target in doc.RootElement.EnumerateArray())
                {
                    var type = target.TryGetProperty("type", out var t) ? t.GetString() : null;
                    var ws = target.TryGetProperty("webSocketDebuggerUrl", out var w) ? w.GetString() : null;
                    if (string.Equals(type, "page", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(ws) &&
                        Uri.TryCreate(ws, UriKind.Absolute, out var wsUri))
                    {
                        return wsUri;
                    }
                }
            }

            await Task.Delay(80, cancellationToken);
        }

        throw new InvalidOperationException("No CDP page target was available.");
    }

    private static IEnumerable<string> GetCandidateBrowserPaths()
    {
        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            return new[]
            {
                Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(localAppData, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(localAppData, "Microsoft", "Edge", "Application", "msedge.exe")
            };
        }

        if (OperatingSystem.IsMacOS())
        {
            return new[]
            {
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
                "/Applications/Chromium.app/Contents/MacOS/Chromium"
            };
        }

        return new[]
        {
            "/usr/bin/google-chrome",
            "/usr/bin/google-chrome-stable",
            "/usr/bin/chromium",
            "/usr/bin/chromium-browser",
            "/snap/bin/chromium",
            "/usr/bin/microsoft-edge"
        };
    }

    private static void TryDeleteDirectory(string path)
    {
        for (var i = 0; i < 3; i++)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                if (i < 2)
                    Thread.Sleep(50);
            }
        }
    }

    private sealed class CdpSession : IDisposable
    {
        private readonly Uri _wsUri;
        private readonly string? _proxyUsername;
        private readonly string? _proxyPassword;
        private readonly ClientWebSocket _ws = new();
        private int _nextId;

        private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
        private string? _apiRequestId;
        private int? _apiHttpStatus;
        private int? _documentHttpStatus;
        private bool _apiLoadingFinished;
        private bool _pageLoaded;

        public CdpSession(Uri wsUri, string? proxyUsername, string? proxyPassword)
        {
            _wsUri = wsUri;
            _proxyUsername = proxyUsername;
            _proxyPassword = proxyPassword;
        }

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            await _ws.ConnectAsync(_wsUri, cancellationToken);
        }

        public async Task<BrowserFetchResult> NavigateAndExtractDigikalaAsync(
            Uri targetUri,
            string externalProductId,
            CancellationToken cancellationToken)
        {
            using var readerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var receiveLoop = Task.Run(() => ReceiveLoopAsync(externalProductId, readerCts.Token), readerCts.Token);

            try
            {
                await SendCommandAsync("Network.enable", null, cancellationToken);
                await SendCommandAsync("Page.enable", null, cancellationToken);
                await SendCommandAsync("Runtime.enable", null, cancellationToken);
                await SendCommandAsync("Network.setExtraHTTPHeaders", new
                {
                    headers = new Dictionary<string, string>
                    {
                        ["Accept-Language"] = "fa-IR,fa;q=0.9,en;q=0.8"
                    }
                }, cancellationToken);

                await SendCommandAsync("Page.addScriptToEvaluateOnNewDocument", new
                {
                    source = "Object.defineProperty(navigator, 'webdriver', { get: () => undefined });"
                }, cancellationToken);

                if (!string.IsNullOrWhiteSpace(_proxyUsername))
                {
                    await SendCommandAsync("Fetch.enable", new
                    {
                        handleAuthRequests = true
                    }, cancellationToken);
                }

                await SendCommandAsync("Page.navigate", new { url = targetUri.AbsoluteUri }, cancellationToken);

                // Wait for either Digikala v2 API XHR capture or page load + settle
                var deadline = DateTime.UtcNow.AddSeconds(14);
                var loadedAt = (DateTime?)null;

                while (DateTime.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
                {
                    if (receiveLoop.IsFaulted)
                        await receiveLoop;

                    if (_apiLoadingFinished && _apiRequestId is not null)
                    {
                        var body = await TryGetResponseBodyAsync(_apiRequestId, cancellationToken);
                        if (!string.IsNullOrWhiteSpace(body) && TryValidateDigikalaJson(body))
                        {
                            return new BrowserFetchResult(true, "application/json", body, HttpStatusCode.OK);
                        }

                        _apiLoadingFinished = false;
                        _apiRequestId = null;
                    }

                    if (_pageLoaded && loadedAt is null)
                        loadedAt = DateTime.UtcNow;

                    if (loadedAt.HasValue && (DateTime.UtcNow - loadedAt.Value).TotalMilliseconds >= 3500)
                        break;

                    await Task.Delay(150, cancellationToken);
                }

                // Attempt direct in-page origin fetch using Chrome's active WAF cookies and TLS session
                var apiUrl = $"https://api.digikala.com/v2/product/{externalProductId}/";
                var fetchResultJson = await EvaluateStringAsync(
                    $$"""
                    (async () => {
                      try {
                        const r = await fetch('{{apiUrl}}', {
                          credentials: 'include',
                          headers: { 'Accept': 'application/json', 'x-web-client': 'desktop' }
                        });
                        const text = await r.text();
                        return JSON.stringify({ status: r.status, body: text });
                      } catch (err) {
                        return JSON.stringify({ status: 0, error: String(err) });
                      }
                    })()
                    """,
                    awaitPromise: true,
                    cancellationToken);

                if (!string.IsNullOrWhiteSpace(fetchResultJson))
                {
                    try
                    {
                        using var evalDoc = JsonDocument.Parse(fetchResultJson);
                        var evalStatus = evalDoc.RootElement.TryGetProperty("status", out var st) ? st.GetInt32() : 0;
                        var evalBody = evalDoc.RootElement.TryGetProperty("body", out var b) ? b.GetString() : null;

                        if (evalStatus == 200 && !string.IsNullOrWhiteSpace(evalBody) && TryValidateDigikalaJson(evalBody))
                        {
                            return new BrowserFetchResult(true, "application/json", evalBody, HttpStatusCode.OK);
                        }

                        if (evalStatus is 401 or 403 or 429)
                            _apiHttpStatus ??= evalStatus;
                    }
                    catch (JsonException)
                    {
                        // Continue to DOM HTML extraction
                    }
                }

                // Fallback: inspect rendered DOM HTML (__NEXT_DATA__, __next_f, JSON-LD)
                var outerHtml = await EvaluateStringAsync(
                    "document.documentElement ? document.documentElement.outerHTML : ''",
                    awaitPromise: false,
                    cancellationToken);

                if (!string.IsNullOrWhiteSpace(outerHtml))
                {
                    return new BrowserFetchResult(
                        true,
                        "text/html",
                        outerHtml,
                        _apiHttpStatus.HasValue ? (HttpStatusCode)_apiHttpStatus.Value :
                        _documentHttpStatus.HasValue ? (HttpStatusCode)_documentHttpStatus.Value : HttpStatusCode.OK);
                }

                var failCode = _apiHttpStatus ?? _documentHttpStatus;
                return new BrowserFetchResult(
                    false,
                    "text/plain",
                    string.Empty,
                    failCode.HasValue ? (HttpStatusCode)failCode.Value : HttpStatusCode.BadGateway,
                    failCode.HasValue ? $"browser upstream HTTP {failCode.Value}" : "empty rendered document");
            }
            finally
            {
                readerCts.Cancel();
                try { await receiveLoop; } catch { /* ignore shutdown */ }
            }
        }

        private static bool TryValidateDigikalaJson(string rawJson)
        {
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                return DigikalaPayloadExtractor.HasDigikalaProductNode(doc.RootElement);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private async Task<string?> TryGetResponseBodyAsync(string requestId, CancellationToken cancellationToken)
        {
            try
            {
                var result = await SendCommandAsync("Network.getResponseBody", new { requestId }, cancellationToken);
                if (!result.TryGetProperty("body", out var bodyEl))
                    return null;

                var body = bodyEl.GetString();
                if (string.IsNullOrEmpty(body))
                    return null;

                var isBase64 = result.TryGetProperty("base64Encoded", out var b64) && b64.GetBoolean();
                if (isBase64)
                    return Encoding.UTF8.GetString(Convert.FromBase64String(body));

                return body;
            }
            catch
            {
                return null;
            }
        }

        private async Task<string?> EvaluateStringAsync(string expression, bool awaitPromise, CancellationToken cancellationToken)
        {
            var result = await SendCommandAsync("Runtime.evaluate", new
            {
                expression,
                awaitPromise,
                returnByValue = true
            }, cancellationToken);

            if (result.TryGetProperty("result", out var resObj) &&
                resObj.TryGetProperty("value", out var valEl) &&
                valEl.ValueKind == JsonValueKind.String)
            {
                return valEl.GetString();
            }

            return null;
        }

        private async Task<JsonElement> SendCommandAsync(string method, object? @params, CancellationToken cancellationToken)
        {
            var id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pending)
                _pending[id] = tcs;

            var payload = JsonSerializer.Serialize(new
            {
                id,
                method,
                @params = @params ?? new { }
            });
            var bytes = Encoding.UTF8.GetBytes(payload);
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return await tcs.Task;
        }

        private async Task ReceiveLoopAsync(string externalProductId, CancellationToken cancellationToken)
        {
            var buffer = new byte[64 * 1024];
            var apiMarker = $"/v2/product/{externalProductId}";

            while (!cancellationToken.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult recv;
                do
                {
                    recv = await _ws.ReceiveAsync(buffer, cancellationToken);
                    if (recv.MessageType == WebSocketMessageType.Close)
                        return;

                    ms.Write(buffer, 0, recv.Count);
                }
                while (!recv.EndOfMessage);

                if (recv.MessageType != WebSocketMessageType.Text)
                    continue;

                using var doc = JsonDocument.Parse(ms.GetBuffer().AsMemory(0, (int)ms.Length));
                var root = doc.RootElement;

                if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var msgId))
                {
                    TaskCompletionSource<JsonElement>? tcs;
                    lock (_pending)
                        _pending.Remove(msgId, out tcs);

                    if (tcs is not null)
                    {
                        if (root.TryGetProperty("error", out var errEl))
                            tcs.TrySetException(new InvalidOperationException(errEl.GetRawText()));
                        else if (root.TryGetProperty("result", out var resEl))
                            tcs.TrySetResult(resEl.Clone());
                        else
                            tcs.TrySetResult(default);
                    }
                    continue;
                }

                if (!root.TryGetProperty("method", out var methodEl))
                    continue;

                var method = methodEl.GetString();
                var parameters = root.TryGetProperty("params", out var pEl) ? pEl : default;

                if (method == "Page.loadEventFired")
                {
                    _pageLoaded = true;
                }
                else if (method == "Network.requestWillBeSent" && parameters.ValueKind == JsonValueKind.Object)
                {
                    var reqType = parameters.TryGetProperty("type", out var rtEl) ? rtEl.GetString() : null;
                    if (string.Equals(reqType, "Document", StringComparison.OrdinalIgnoreCase) &&
                        parameters.TryGetProperty("request", out var reqObj) &&
                        reqObj.ValueKind == JsonValueKind.Object &&
                        reqObj.TryGetProperty("url", out var navUrlEl))
                    {
                        var navUrl = navUrlEl.GetString();
                        if (!string.IsNullOrWhiteSpace(navUrl) &&
                            !string.Equals(navUrl, "about:blank", StringComparison.OrdinalIgnoreCase) &&
                            !SafeExternalUrlValidator.TryValidateUrl(navUrl, out _, out var ssrfErr))
                        {
                            throw new SsrfValidationException(ssrfErr ?? "تغییر مسیر مرورگر به آدرس غیرمجاز مسدود شد.");
                        }
                    }
                }
                else if (method == "Network.responseReceived" && parameters.ValueKind == JsonValueKind.Object)
                {
                    var type = parameters.TryGetProperty("type", out var tEl) ? tEl.GetString() : null;
                    if (parameters.TryGetProperty("response", out var respEl) && respEl.ValueKind == JsonValueKind.Object)
                    {
                        var url = respEl.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? string.Empty : string.Empty;
                        var status = respEl.TryGetProperty("status", out var sEl) ? sEl.GetInt32() : 0;

                        if (string.Equals(type, "Document", StringComparison.OrdinalIgnoreCase))
                            _documentHttpStatus = status;

                        if (url.Contains("api.digikala.com", StringComparison.OrdinalIgnoreCase) &&
                            url.Contains(apiMarker, StringComparison.OrdinalIgnoreCase))
                        {
                            _apiHttpStatus = status;
                            if (status == 200 && parameters.TryGetProperty("requestId", out var reqIdEl))
                            {
                                _apiRequestId = reqIdEl.GetString();
                                _apiLoadingFinished = false;
                            }
                        }
                    }
                }
                else if (method == "Network.loadingFinished" && parameters.ValueKind == JsonValueKind.Object)
                {
                    var reqId = parameters.TryGetProperty("requestId", out var reqIdEl) ? reqIdEl.GetString() : null;
                    if (!string.IsNullOrEmpty(reqId) && string.Equals(reqId, _apiRequestId, StringComparison.Ordinal))
                        _apiLoadingFinished = true;
                }
                else if (method == "Fetch.requestPaused" && parameters.ValueKind == JsonValueKind.Object)
                {
                    var reqId = parameters.TryGetProperty("requestId", out var reqIdEl) ? reqIdEl.GetString() : null;
                    if (!string.IsNullOrEmpty(reqId))
                        _ = SendCommandAsync("Fetch.continueRequest", new { requestId = reqId }, cancellationToken);
                }
                else if (method == "Fetch.authRequired" && parameters.ValueKind == JsonValueKind.Object)
                {
                    var reqId = parameters.TryGetProperty("requestId", out var reqIdEl) ? reqIdEl.GetString() : null;
                    if (!string.IsNullOrEmpty(reqId))
                    {
                        _ = SendCommandAsync("Fetch.continueWithAuth", new
                        {
                            requestId = reqId,
                            authChallengeResponse = new
                            {
                                response = "ProvideCredentials",
                                username = _proxyUsername ?? string.Empty,
                                password = _proxyPassword ?? string.Empty
                            }
                        }, cancellationToken);
                    }
                }
            }
        }

        public void Dispose()
        {
            _ws.Dispose();
        }
    }
}
