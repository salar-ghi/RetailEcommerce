using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Application.Common;

public static class ETagHelper
{
    private static readonly JsonSerializerOptions ETagJsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string ComputeETag<T>(T payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, ETagJsonOptions);
        var hash = SHA256.HashData(bytes);
        return $"\"{Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant()}\"";
    }
}
