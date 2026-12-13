using System.Net;
using System.Net.Sockets;

namespace Application.Common;

public sealed class SsrfValidationException : ArgumentException
{
    public SsrfValidationException(string message) : base(message) { }
    public SsrfValidationException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Validates external URLs and resolved IP addresses to prevent Server-Side Request Forgery (SSRF),
/// blocking loopback, RFC1918 private networks, link-local / cloud metadata (169.254.0.0/16),
/// CGNAT, multicast, reserved ranges, and IPv6 equivalents (including IPv4-mapped IPv6).
/// </summary>
public static class SafeExternalUrlValidator
{
    public const int MaxUrlLength = 2048;

    private static readonly HashSet<string> BlockedHostnames = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost",
        "localhost.localdomain",
        "ip6-localhost",
        "ip6-loopback",
        "metadata.google.internal",
        "metadata",
        "instance-data"
    };

    private static readonly string[] BlockedHostSuffixes =
    {
        ".localhost",
        ".local",
        ".internal",
        ".home.arpa"
    };

    public static Uri ValidateUrl(string? rawUrl)
    {
        if (!TryValidateUrl(rawUrl, out var uri, out var error))
            throw new SsrfValidationException(error ?? "آدرس اینترنتی نامعتبر یا غیرمجاز است.");

        return uri!;
    }

    public static bool TryValidateUrl(string? rawUrl, out Uri? uri, out string? error)
    {
        uri = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            error = "آدرس URL الزامی است.";
            return false;
        }

        var trimmed = rawUrl.Trim();
        if (trimmed.Length > MaxUrlLength)
        {
            error = $"طول آدرس URL نباید بیشتر از {MaxUrlLength} کاراکتر باشد.";
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
        {
            error = "ساختار آدرس URL معتبر نیست.";
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            error = "فقط پروتکل‌های http و https مجاز هستند.";
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "استفاده از اطلاعات احراز هویت در آدرس URL مجاز نیست.";
            return false;
        }

        if (!parsed.IsDefaultPort && parsed.Port is not (80 or 443))
        {
            error = "پورت مقصد در آدرس URL مجاز نیست.";
            return false;
        }

        var host = parsed.DnsSafeHost?.Trim().TrimEnd('.') ?? string.Empty;
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "نام میزبان (Host) در آدرس URL نامعتبر است.";
            return false;
        }

        if (IsBlockedHostname(host))
        {
            error = "دسترسی به میزبان‌های محلی یا شبکه داخلی مجاز نیست.";
            return false;
        }

        if (IPAddress.TryParse(host, out var literalIp))
        {
            if (!IsPublicIpAddress(literalIp))
            {
                error = "دسترسی به آدرس‌های IP داخلی، خصوصی یا رزروشده مجاز نیست.";
                return false;
            }
        }

        uri = parsed;
        return true;
    }

    public static bool IsBlockedHostname(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return true;

        var normalized = host.Trim().TrimEnd('.');
        if (BlockedHostnames.Contains(normalized))
            return true;

        foreach (var suffix in BlockedHostSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // Reject single-label intranet hostnames when not a valid IP literal
        if (!IPAddress.TryParse(normalized, out _) && !normalized.Contains('.'))
            return true;

        return false;
    }

    public static bool IsPublicIpAddress(IPAddress? address)
    {
        if (address is null)
            return false;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return IsPublicIpv4Bytes(b[0], b[1], b[2], b[3]);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) ||
                address.Equals(IPAddress.IPv6Loopback) ||
                address.Equals(IPAddress.IPv6None))
            {
                return false;
            }

            var b = address.GetAddressBytes();

            // ::ffff:0:0/96 or deprecated IPv4-compatible ::/96
            var first10Zero = true;
            for (var i = 0; i < 10; i++)
            {
                if (b[i] != 0)
                {
                    first10Zero = false;
                    break;
                }
            }

            if (first10Zero && ((b[10] == 0 && b[11] == 0) || (b[10] == 0xFF && b[11] == 0xFF)))
                return IsPublicIpv4Bytes(b[12], b[13], b[14], b[15]);

            // NAT64 well-known prefix 64:ff9b::/96 embedding IPv4 in last 32 bits
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 &&
                b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
            {
                return IsPublicIpv4Bytes(b[12], b[13], b[14], b[15]);
            }

            // fc00::/7 Unique Local Addresses (ULA)
            if ((b[0] & 0xFE) == 0xFC)
                return false;

            // fe80::/10 Link-Local & fec0::/10 deprecated Site-Local
            if (b[0] == 0xFE && ((b[1] & 0xC0) == 0x80 || (b[1] & 0xC0) == 0xC0))
                return false;

            // ff00::/8 Multicast
            if (b[0] == 0xFF)
                return false;

            // 2001:db8::/32 Documentation prefix
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
                return false;

            // 100::/64 Discard-Only Address Block
            if (b[0] == 0x01 && b[1] == 0x00 && b[2] == 0 && b[3] == 0 &&
                b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    private static bool IsPublicIpv4Bytes(byte b0, byte b1, byte b2, byte b3)
    {
        // 0.0.0.0/8 ("This" network / unspecified)
        if (b0 == 0)
            return false;

        // 10.0.0.0/8 (Private-Use)
        if (b0 == 10)
            return false;

        // 100.64.0.0/10 (Shared Address Space / CGNAT)
        if (b0 == 100 && (b1 & 0xC0) == 64)
            return false;

        // 127.0.0.0/8 (Loopback)
        if (b0 == 127)
            return false;

        // 169.254.0.0/16 (Link-Local / Cloud Metadata 169.254.169.254)
        if (b0 == 169 && b1 == 254)
            return false;

        // 172.16.0.0/12 (Private-Use)
        if (b0 == 172 && b1 >= 16 && b1 <= 31)
            return false;

        // 192.0.0.0/24 (IETF Protocol Assignments) & 192.0.2.0/24 (TEST-NET-1)
        if (b0 == 192 && b1 == 0 && (b2 == 0 || b2 == 2))
            return false;

        // 192.168.0.0/16 (Private-Use)
        if (b0 == 192 && b1 == 168)
            return false;

        // 198.18.0.0/15 (Benchmarking) & 198.51.100.0/24 (TEST-NET-2)
        if (b0 == 198 && (b1 == 18 || b1 == 19 || (b1 == 51 && b2 == 100)))
            return false;

        // 203.0.113.0/24 (TEST-NET-3)
        if (b0 == 203 && b1 == 0 && b2 == 113)
            return false;

        // 224.0.0.0/4 (Multicast) & 240.0.0.0/4 (Reserved / Broadcast 255.255.255.255)
        if (b0 >= 224)
            return false;

        _ = b3;
        return true;
    }
}
