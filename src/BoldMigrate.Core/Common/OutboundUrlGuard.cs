using System.Net;

namespace BoldMigrate.Core.Common;

/// <summary>
/// Validates operator-supplied server URLs before Bold Reports Migrate makes a server-side request to them.
///
/// Bold Reports Migrate exists to talk to internal SSRS/PBIRS and Bold Reports hosts, so a blanket SSRF
/// block is not possible — loopback and private addresses are legitimate targets. What this guard
/// does stop is the class of destination that is never a report server and is the classic SSRF
/// payoff: cloud instance-metadata endpoints and other link-local addresses. On Windows the
/// adapters fall back to <c>CredentialCache.DefaultCredentials</c>, so an unguarded URL would also
/// send the service account's NTLM/Kerberos identity to whatever host was named.
///
/// Operators who want a strict perimeter can additionally set BoldReportsMigrate:AllowedSourceHosts.
/// </summary>
public static class OutboundUrlGuard
{
    /// <summary>Host names that resolve to cloud instance metadata services.</summary>
    private static readonly string[] BlockedHostNames =
    [
        "metadata.google.internal",
        "metadata.goog",
        "instance-data"
    ];

    public sealed record Result(bool Allowed, string? Reason)
    {
        public static readonly Result Ok = new(true, null);
        public static Result Deny(string reason) => new(false, reason);
    }

    /// <summary>
    /// Checks whether Bold Reports Migrate may issue a server-side request to <paramref name="url"/>.
    /// </summary>
    /// <param name="url">The operator-supplied absolute URL.</param>
    /// <param name="allowedHosts">
    /// Optional operator allowlist. When non-empty, the target host must match one of its entries
    /// (case-insensitive, exact host match).
    /// </param>
    public static Result Check(string? url, IReadOnlyCollection<string>? allowedHosts = null)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return Result.Deny("Server URL is required.");
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return Result.Deny("Server URL is not a valid absolute URL.");
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return Result.Deny($"Unsupported URL scheme '{uri.Scheme}'. Only http and https are allowed.");
        }

        var host = uri.Host;

        if (BlockedHostNames.Any(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Deny("Cloud instance metadata endpoints are not valid report servers and are blocked.");
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            // A literal address is exactly what the operator asked for, so an fe80:: literal is
            // refused along with the metadata endpoints: it is never a report server address.
            if (IsMetadataAddress(ip, includeIpv6LinkLocal: true))
            {
                return Result.Deny(
                    "Link-local addresses (including cloud instance metadata at 169.254.169.254) are blocked.");
            }
        }
        else
        {
            // A DNS name that resolves to the metadata address (169.254.169.254.nip.io and the like)
            // would otherwise walk straight past the literal-IP check above. Resolution failure is
            // left to the caller: a name that does not resolve cannot be connected to either.
            //
            // IPv6 link-local is deliberately NOT grounds to reject a name. An intranet host
            // resolved over mDNS/LLMNR/NetBIOS — which is how a report server on the same LAN or
            // the same machine as the desktop app is usually found — reports its fe80:: adapter
            // addresses alongside its routable ones, so rejecting the name on any fe80:: hit blocks
            // ordinary SSRS servers. Nothing is given up: no cloud metadata service lives on
            // fe80::. The IPv6 endpoint that does exist, AWS's fd00:ec2::254, is a ULA and is
            // matched below, and every 169.254.169.254-style IPv4 endpoint is still matched here.
            foreach (var resolved in ResolveQuietly(host))
            {
                if (IsMetadataAddress(resolved, includeIpv6LinkLocal: false))
                {
                    return Result.Deny(
                        $"Host '{host}' resolves to a blocked address ({resolved}).");
                }
            }
        }

        if (allowedHosts is { Count: > 0 })
        {
            var permitted = allowedHosts
                .Where(h => !string.IsNullOrWhiteSpace(h))
                .Any(h => string.Equals(h.Trim(), host, StringComparison.OrdinalIgnoreCase));

            if (!permitted)
            {
                return Result.Deny($"Host '{host}' is not listed in BoldReportsMigrate:AllowedSourceHosts.");
            }
        }

        return Result.Ok;
    }

    /// <summary>
    /// Resolves a host name, swallowing every failure. A name that cannot be resolved is not a
    /// bypass: the outbound request would not reach anything either.
    /// </summary>
    private static IPAddress[] ResolveQuietly(string host)
    {
        try
        {
            return System.Net.Dns.GetHostAddresses(host);
        }
        catch (System.Net.Sockets.SocketException)
        {
            return [];
        }
        catch (ArgumentException)
        {
            return [];
        }
    }

    /// <summary>
    /// Link-local, plus the fixed metadata addresses of clouds that do not use 169.254.
    /// </summary>
    /// <param name="includeIpv6LinkLocal">
    /// Whether an fe80::/10 address counts. True for an address the operator typed, false for one
    /// merely resolved from a host name — see the call site for why.
    /// </param>
    private static bool IsMetadataAddress(IPAddress ip, bool includeIpv6LinkLocal)
    {
        if (IsLinkLocal(ip, includeIpv6LinkLocal)) return true;

        // Alibaba Cloud instance metadata, and the AWS IPv6 IMDS endpoint. Both are single
        // addresses, so blocking them cannot catch a legitimate report server the way blocking
        // the surrounding ranges (100.64.0.0/10 CGNAT, fd00::/8 ULA) would.
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            if (bytes[0] == 100 && bytes[1] == 100 && bytes[2] == 100 && bytes[3] == 200) return true;
        }

        if (ip.IsIPv4MappedToIPv6) return IsMetadataAddress(ip.MapToIPv4(), includeIpv6LinkLocal);

        return IPAddress.TryParse("fd00:ec2::254", out var awsV6) && ip.Equals(awsV6);
    }

    private static bool IsLinkLocal(IPAddress ip, bool includeIpv6LinkLocal)
    {
        if (includeIpv6LinkLocal && ip.IsIPv6LinkLocal) return true;

        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            // 169.254.0.0/16 — RFC 3927, and where 169.254.169.254 metadata lives.
            return bytes[0] == 169 && bytes[1] == 254;
        }

        // IPv4-mapped IPv6 (::ffff:169.254.169.254) must not slip past the check above. The IPv4
        // rule applies whatever the flag says — it is the metadata range itself, not fe80::.
        if (ip.IsIPv4MappedToIPv6)
        {
            return IsLinkLocal(ip.MapToIPv4(), includeIpv6LinkLocal);
        }

        return false;
    }
}
