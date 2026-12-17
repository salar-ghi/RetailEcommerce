using System.Net;

namespace Application.Interfaces;

public sealed record SafeExternalHttpResponse(
    HttpStatusCode StatusCode,
    string ContentType,
    byte[] BodyBytes,
    Uri FinalUri);

public interface ISafeExternalHttpClient
{
    Task<SafeExternalHttpResponse> GetAsync(
        Uri targetUri,
        int maxResponseBytes,
        string acceptHeader,
        CancellationToken cancellationToken = default) =>
        GetAsync(targetUri, maxResponseBytes, acceptHeader, extraHeaders: null, cancellationToken);

    Task<SafeExternalHttpResponse> GetAsync(
        Uri targetUri,
        int maxResponseBytes,
        string acceptHeader,
        Dictionary<string, string>? extraHeaders,
        CancellationToken cancellationToken = default);
}
