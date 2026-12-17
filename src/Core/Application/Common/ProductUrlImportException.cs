using System.Net;

namespace Application.Common;

/// <summary>
/// Exception raised when external product URL import fails across all attempted fetch strategies,
/// carrying structured upstream diagnostics so callers can surface actionable causes and manual fallback options.
/// </summary>
public sealed class ProductUrlImportException : HttpRequestException
{
    public string? UpstreamHost { get; }
    public int? UpstreamStatusCode { get; }
    public IReadOnlyList<string> AttemptedStrategies { get; }
    public bool CanUseManualFallback { get; }
    public string? DiagnosticDetails { get; }
    public bool IsTimeout { get; }

    public ProductUrlImportException(
        string message,
        HttpStatusCode? statusCode,
        string? upstreamHost,
        IReadOnlyList<string> attemptedStrategies,
        bool canUseManualFallback = true,
        string? diagnosticDetails = null,
        bool isTimeout = false,
        Exception? innerException = null)
        : base(message, innerException, statusCode)
    {
        UpstreamHost = upstreamHost;
        UpstreamStatusCode = statusCode.HasValue ? (int)statusCode.Value : null;
        AttemptedStrategies = attemptedStrategies ?? Array.Empty<string>();
        CanUseManualFallback = canUseManualFallback;
        DiagnosticDetails = diagnosticDetails;
        IsTimeout = isTimeout;
    }
}
