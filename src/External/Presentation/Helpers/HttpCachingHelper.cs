using Microsoft.AspNetCore.Mvc.Filters;

namespace Presentation.Helpers;

/// <summary>
/// Shared HTTP caching helpers for public storefront read endpoints (Cache-Control + ETag/304)
/// and private/mutating endpoints (Cache-Control: private, no-store).
/// </summary>
public static class HttpCachingHelper
{
    public const string PublicCacheControlValue = "public, max-age=30, stale-while-revalidate=60";
    public const string HomePublicCacheControlValue = "public, max-age=60, stale-while-revalidate=300";
    public const string PrivateNoStoreValue = "private, no-store";

    public static string ComputeETag<T>(T payload)
    {
        return ETagHelper.ComputeETag(payload);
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
        string? eTag = null,
        string? cacheControl = null)
    {
        var resolvedETag = string.IsNullOrWhiteSpace(eTag) ? ComputeETag(payload) : eTag;
        var resolvedCacheControl = string.IsNullOrWhiteSpace(cacheControl) ? PublicCacheControlValue : cacheControl;
        var response = controller.Response;
        if (response is not null)
        {
            response.Headers.CacheControl = resolvedCacheControl;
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
