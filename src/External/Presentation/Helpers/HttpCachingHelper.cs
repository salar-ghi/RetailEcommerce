using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Presentation.Helpers;

/// <summary>
/// Shared HTTP caching helpers for public storefront read endpoints (Cache-Control + ETag/304)
/// and private/mutating endpoints (Cache-Control: private, no-store).
/// </summary>
public static class HttpCachingHelper
{
    public const string PublicCacheControlValue = "public, max-age=30, stale-while-revalidate=60";
    public const string PrivateNoStoreValue = "private, no-store";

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

    public static bool IsNotModified(HttpRequest? request, string eTag)
    {
        if (request is null || string.IsNullOrWhiteSpace(eTag))
        {
            return false;
        }

        if (!request.Headers.TryGetValue("If-None-Match", out var rawHeader))
        {
            return false;
        }

        var targetTag = StripWeakPrefix(eTag.Trim());
        foreach (var value in rawHeader)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            foreach (var candidate in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (candidate == "*")
                {
                    return true;
                }

                if (string.Equals(StripWeakPrefix(candidate), targetTag, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static IActionResult OkWithPublicCacheOrNotModified<T>(
        ControllerBase controller,
        T payload,
        string? eTag = null)
    {
        var resolvedETag = string.IsNullOrWhiteSpace(eTag) ? ComputeETag(payload) : eTag;
        var response = controller.Response;
        if (response is not null)
        {
            response.Headers.CacheControl = PublicCacheControlValue;
            response.Headers.ETag = resolvedETag;
        }

        if (IsNotModified(controller.Request, resolvedETag))
        {
            return controller.StatusCode(StatusCodes.Status304NotModified);
        }

        return controller.Ok(payload);
    }

    public static void ApplyPrivateNoStore(HttpResponse? response)
    {
        if (response is not null)
        {
            response.Headers.CacheControl = PrivateNoStoreValue;
        }
    }

    private static string StripWeakPrefix(string tag)
    {
        return tag.StartsWith("W/", StringComparison.OrdinalIgnoreCase)
            ? tag[2..].Trim()
            : tag;
    }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class PrivateNoStoreAttribute : ActionFilterAttribute
{
    public override void OnResultExecuting(ResultExecutingContext context)
    {
        HttpCachingHelper.ApplyPrivateNoStore(context.HttpContext.Response);
        base.OnResultExecuting(context);
    }
}
