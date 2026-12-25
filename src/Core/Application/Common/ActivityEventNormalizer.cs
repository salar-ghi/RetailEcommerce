using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Application.Common;

public static class ActivityEventNormalizer
{
    public const int MaxBatchEvents = 50;
    public const int MaxMetadataChars = 4096;
    public static readonly TimeSpan MaxClockDrift = TimeSpan.FromHours(24);

    /// <summary>
    /// Whitelisted event types matching bazaar-azad/src/lib/activity/types.ts
    /// plus legacy store-panel/storefront actions.
    /// </summary>
    public static readonly IReadOnlySet<string> AllowedEventTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        // Storefront (bazaar-azad transport.ts)
        "session_start",
        "page_view",
        "page_leave",
        "banner_impression",
        "banner_click",
        "search_performed",
        "filter_applied",
        "product_impression",
        "product_click",
        "product_quick_view",
        "product_view",
        "product_variant_select",
        "product_tab_view",
        "product_engagement",
        "wishlist_toggle",
        "compare_toggle",
        "product_share",
        "add_to_cart",
        "update_cart_qty",
        "remove_from_cart",
        "cart_view",
        "checkout_step",
        "checkout_friction",
        "promo_code_attempt",
        "purchase",
        "user_identify",
        "web_vital",
        "web_vitals",
        // Legacy / store-panel actions preserved for backward compatibility
        "search",
        "filter_category",
        "stock_update",
        "product_edit",
        "order_status_change",
        "admin_edit"
    };

    private static readonly HashSet<string> LowPriorityTypes = new(StringComparer.Ordinal)
    {
        "product_impression",
        "banner_impression"
    };

    private static readonly HashSet<string> CriticalPriorityTypes = new(StringComparer.Ordinal)
    {
        "purchase",
        "add_to_cart",
        "checkout_step",
        "checkout_friction",
        "user_identify",
        "session_start"
    };

    private static readonly HashSet<string> AllowedEntityTypes = new(StringComparer.Ordinal)
    {
        "product",
        "category",
        "banner",
        "order",
        "search",
        "cart",
        "checkout",
        "user",
        "brand",
        "performance",
        "web_vital",
        "page"
    };

    private static readonly HashSet<string> AllowedDeviceTypes = new(StringComparer.Ordinal)
    {
        "mobile",
        "tablet",
        "desktop"
    };

    public static string? NormalizeWhitelistedEventType(string? rawEventType)
    {
        if (string.IsNullOrWhiteSpace(rawEventType))
            return null;

        var normalized = rawEventType.Trim().ToLowerInvariant();
        return AllowedEventTypes.Contains(normalized) ? normalized : null;
    }

    public static ActivityEventPriority ClassifyPriority(string normalizedEventType)
    {
        if (CriticalPriorityTypes.Contains(normalizedEventType))
            return ActivityEventPriority.Critical;

        if (LowPriorityTypes.Contains(normalizedEventType))
            return ActivityEventPriority.Low;

        return ActivityEventPriority.Normal;
    }

    public static string? NormalizeEntityType(string? rawEntityType)
    {
        if (string.IsNullOrWhiteSpace(rawEntityType))
            return null;

        var normalized = rawEntityType.Trim().ToLowerInvariant();
        return AllowedEntityTypes.Contains(normalized) ? normalized : Truncate(normalized, 100);
    }

    public static string? NormalizeDeviceType(string? rawDeviceType, string? userAgent)
    {
        if (!string.IsNullOrWhiteSpace(rawDeviceType))
        {
            var normalized = rawDeviceType.Trim().ToLowerInvariant();
            if (AllowedDeviceTypes.Contains(normalized))
                return normalized;
        }

        if (string.IsNullOrWhiteSpace(userAgent))
            return null;

        if (userAgent.Contains("iPad", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("Tablet", StringComparison.OrdinalIgnoreCase))
            return "tablet";

        if (userAgent.Contains("Mobile", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase) ||
            userAgent.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
            return "mobile";

        return "desktop";
    }

    public static string NormalizeEventId(string? rawEventId)
    {
        if (string.IsNullOrWhiteSpace(rawEventId))
            return Guid.NewGuid().ToString("D");

        var trimmed = rawEventId.Trim();
        if (Guid.TryParse(trimmed, out var parsed))
            return parsed.ToString("D");

        return Truncate(trimmed, 40)!;
    }

    /// <summary>
    /// Clamps client OccurredAt to ±24 hours around ReceivedAtUtc so tampered or
    /// severely drifted device clocks cannot corrupt daily rollups or partitions.
    /// </summary>
    public static DateTime ClampOccurredAtUtc(DateTime? clientOccurredAt, DateTime receivedAtUtc)
    {
        var serverUtc = receivedAtUtc.Kind == DateTimeKind.Utc
            ? receivedAtUtc
            : DateTime.SpecifyKind(receivedAtUtc, DateTimeKind.Utc);

        if (!clientOccurredAt.HasValue)
            return serverUtc;

        var clientUtc = clientOccurredAt.Value.Kind switch
        {
            DateTimeKind.Utc => clientOccurredAt.Value,
            DateTimeKind.Local => clientOccurredAt.Value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(clientOccurredAt.Value, DateTimeKind.Utc)
        };

        var drift = (clientUtc - serverUtc).Duration();
        return drift > MaxClockDrift ? serverUtc : clientUtc;
    }

    /// <summary>
    /// Normalizes a resolved client IP address (unwrapping IPv4-mapped IPv6 and truncating to 45 chars).
    /// </summary>
    public static string? NormalizeIpAddress(string? ipAddress)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
            return null;

        if (ClientIpResolver.TryParseIp(ipAddress, out var parsed))
        {
            var text = parsed.ToString();
            return text.Length <= ClientIpResolver.MaxIpLength ? text : text[..ClientIpResolver.MaxIpLength];
        }

        return Truncate(ipAddress, ClientIpResolver.MaxIpLength);
    }

    /// <summary>
    /// Produces a privacy-safe masked representation of an IP address:
    /// IPv4 a.b.c.d -> a.b.c.x; IPv6 -> /48 prefix (e.g., 2001:db8:85a3::/48).
    /// </summary>
    public static string? MaskIpAddress(string? ipAddress)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
            return null;

        if (!ClientIpResolver.TryParseIp(ipAddress, out var parsed))
            return null;

        if (parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = parsed.GetAddressBytes();
            return $"{bytes[0]}.{bytes[1]}.{bytes[2]}.x";
        }

        if (parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            var bytes = parsed.GetAddressBytes();
            var h1 = ((bytes[0] << 8) | bytes[1]).ToString("x");
            var h2 = ((bytes[2] << 8) | bytes[3]).ToString("x");
            var h3 = ((bytes[4] << 8) | bytes[5]).ToString("x");
            return $"{h1}:{h2}:{h3}::/48";
        }

        return null;
    }

    /// <summary>
    /// Computes a privacy-safe 30-day rolling (monthly bucket yyyy-MM) salted SHA-256 hash
    /// of the client IP so repeat anonymous visits remain correlatable across days while
    /// rotating automatically each UTC month.
    /// </summary>
    public static string? ComputeRollingIpHash(string? ipAddress, DateTime utcNow, string saltSecret)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
            return null;

        var normalizedIp = NormalizeIpAddress(ipAddress);
        if (string.IsNullOrWhiteSpace(normalizedIp))
            return null;

        var monthBucket = (utcNow.Kind == DateTimeKind.Utc ? utcNow : utcNow.ToUniversalTime()).ToString("yyyy-MM");
        var material = $"{monthBucket}:{saltSecret}:{normalizedIp}";
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    /// <summary>
    /// Backward-compatible wrapper delegating to the 30-day rolling month-bucket IP hash.
    /// </summary>
    public static string? ComputeDailyIpHash(string? ipAddress, DateTime utcNow, string saltSecret)
        => ComputeRollingIpHash(ipAddress, utcNow, saltSecret);

    public static string ParseUserAgentFamily(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return "Unknown";

        var ua = userAgent;
        if (ua.Contains("bot", StringComparison.OrdinalIgnoreCase) ||
            ua.Contains("spider", StringComparison.OrdinalIgnoreCase) ||
            ua.Contains("crawl", StringComparison.OrdinalIgnoreCase) ||
            ua.Contains("headless", StringComparison.OrdinalIgnoreCase))
            return "Bot";

        var browser = ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase) ? "Edge"
            : ua.Contains("OPR/", StringComparison.OrdinalIgnoreCase) || ua.Contains("Opera", StringComparison.OrdinalIgnoreCase) ? "Opera"
            : ua.Contains("Firefox/", StringComparison.OrdinalIgnoreCase) || ua.Contains("FxiOS/", StringComparison.OrdinalIgnoreCase) ? "Firefox"
            : ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) || ua.Contains("CriOS/", StringComparison.OrdinalIgnoreCase) ? "Chrome"
            : ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase) ? "Safari"
            : "Other";

        var os = ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || ua.Contains("iPad", StringComparison.OrdinalIgnoreCase) ? "iOS"
            : ua.Contains("Android", StringComparison.OrdinalIgnoreCase) ? "Android"
            : ua.Contains("Windows", StringComparison.OrdinalIgnoreCase) ? "Windows"
            : ua.Contains("Mac OS", StringComparison.OrdinalIgnoreCase) || ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) ? "macOS"
            : ua.Contains("Linux", StringComparison.OrdinalIgnoreCase) ? "Linux"
            : "Other";

        return $"{browser} / {os}";
    }

    public static string NormalizePlatform(string? platform)
    {
        if (string.IsNullOrWhiteSpace(platform))
            return "bazaar-azad";

        var trimmed = platform.Trim().ToLowerInvariant();
        if (trimmed.Contains("store") || trimmed.Contains("panel") || trimmed.Contains("admin"))
            return "store-panel";

        return "bazaar-azad";
    }

    public static string? SerializeMetadata(Dictionary<string, JsonElement>? metadata, string? fallbackJson = null)
    {
        if (metadata is { Count: > 0 })
        {
            var json = JsonSerializer.Serialize(metadata);
            return json.Length <= MaxMetadataChars ? json : json[..MaxMetadataChars];
        }

        if (string.IsNullOrWhiteSpace(fallbackJson))
            return null;

        var trimmed = fallbackJson.Trim();
        return trimmed.Length <= MaxMetadataChars ? trimmed : trimmed[..MaxMetadataChars];
    }

    public static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
