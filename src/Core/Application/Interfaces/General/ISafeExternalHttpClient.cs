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
        CancellationToken cancellationToken = default);
}
