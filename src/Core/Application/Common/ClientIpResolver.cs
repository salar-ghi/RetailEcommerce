using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Http;

namespace Application.Common;

/// <summary>
/// Resolves the real client IP behind Docker, Nginx, ArvanCloud, and Cloudflare proxies.
/// Header precedence: CF-Connecting-IP, Ar-Real-IP, X-Real-IP, first valid non-private
/// IP in X-Forwarded-For, falling back to HttpContext.Connection.RemoteIpAddress.
/// </summary>
public static class ClientIpResolver
{
    public const int MaxIpLength = 45;

    private static readonly string[] SingleIpHeaders =
    {
        "CF-Connecting-IP",
        "Ar-Real-IP",
        "X-Real-IP"
    };

    public static string? Resolve(HttpContext? httpContext)
    {
        if (httpContext == null)
            return null;

        var headers = httpContext.Request?.Headers;
        if (headers != null)
        {
            foreach (var headerName in SingleIpHeaders)
            {
                if (!headers.TryGetValue(headerName, out var values))
                    continue;

                foreach (var raw in values)
                {
                    if (TryParseIp(raw, out var ip))
                        return FormatIp(ip);
                }
            }

            if (headers.TryGetValue("X-Forwarded-For", out var xffValues))
            {
                foreach (var rawHeader in xffValues)
                {
                    if (string.IsNullOrWhiteSpace(rawHeader))
                        continue;

                    foreach (var part in rawHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (TryParseIp(part, out var ip) && !IsPrivateOrReserved(ip))
                            return FormatIp(ip);
                    }
                }
            }
        }

        var remoteIp = httpContext.Connection?.RemoteIpAddress;
        if (remoteIp != null)
        {
            if (remoteIp.IsIPv4MappedToIPv6)
                remoteIp = remoteIp.MapToIPv4();
            return FormatIp(remoteIp);
        }

        return null;
    }

    public static bool TryParseIp(string? raw, out IPAddress address)
    {
        address = IPAddress.None;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var candidate = raw.Trim().Trim('"');

        // Bracketed IPv6 with optional port: [2001:db8::1]:443
        if (candidate.StartsWith('['))
        {
            var closeBracket = candidate.IndexOf(']');
            if (closeBracket > 1)
                candidate = candidate[1..closeBracket];
        }
        else
        {
            // IPv4 with port: 5.120.42.1:54321
            var firstColon = candidate.IndexOf(':');
            if (firstColon > 0 && candidate.IndexOf(':', firstColon + 1) < 0)
            {
                candidate = candidate[..firstColon];
            }
        }

        if (!IPAddress.TryParse(candidate, out var parsed) || parsed == null)
            return false;

        if (parsed.IsIPv4MappedToIPv6)
            parsed = parsed.MapToIPv4();

        address = parsed;
        return true;
    }

    public static bool IsPrivateOrReserved(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return true;

        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None))
            return true;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] switch
            {
                0 => true,                                            // 0.0.0.0/8
                10 => true,                                           // 10.0.0.0/8 (RFC1918)
                100 => bytes[1] is >= 64 and <= 127,                  // 100.64.0.0/10 (CGNAT)
                127 => true,                                          // 127.0.0.0/8 (Loopback)
                169 => bytes[1] == 254,                               // 169.254.0.0/16 (Link-local)
                172 => bytes[1] is >= 16 and <= 31,                   // 172.16.0.0/12 (RFC1918)
                192 => bytes[1] == 168 || (bytes[1] == 0 && bytes[2] == 0), // 192.168.0.0/16, 192.0.0.0/24
                _ => false
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
                return true;

            var bytes = address.GetAddressBytes();
            // fc00::/7 (Unique Local Address)
            if ((bytes[0] & 0xFE) == 0xFC)
                return true;
        }

        return false;
    }

    private static string FormatIp(IPAddress ip)
    {
        var text = ip.ToString();
        return text.Length <= MaxIpLength ? text : text[..MaxIpLength];
    }
}
