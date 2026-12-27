using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Application.Common;

public static class ETagHelper
{
    public static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string ComputeETag<T>(T payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, SerializerOptions);
        return ComputeETagFromBytes(bytes);
    }

    public static string ComputeETagFromBytes(ReadOnlySpan<byte> utf8Bytes)
    {
        var hash = SHA256.HashData(utf8Bytes);
        return $"\"{Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant()}\"";
    }
}
