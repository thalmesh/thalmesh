using System.Net;
using System.Net.Sockets;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// Tells which configured hub URL a leaf from /leafz is connected to, by port and address. Host names are resolved
/// at most every five minutes, not on every check, and addresses are compared as addresses (an IPv4 address mapped
/// into IPv6 equals the IPv4 one).
/// </summary>
internal sealed class HubMatcher(TimeProvider clock)
{
    private static readonly TimeSpan Refresh = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (IPAddress[] Addresses, DateTimeOffset At)> resolved = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Index of the scope's hub URL the scope's leaf is on, or -1 when it has none or none matches.</summary>
    public int IndexOf(NodeScopeLink scope, IReadOnlyList<LeafLink> links) => Find(scope, links).Index;

    /// <summary>Like <see cref="IndexOf"/>, with the matched leaf (null when the index is -1).</summary>
    public (int Index, LeafLink? Link) Find(NodeScopeLink scope, IReadOnlyList<LeafLink> links)
    {
        var link = links.FirstOrDefault(l => l.Account == scope.Scope);
        if (link is null || !IPAddress.TryParse(link.Ip, out var ip))
        {
            return (-1, null);
        }

        ip = Normal(ip);
        for (var i = 0; i < scope.HubLeafUrls.Count; i++)
        {
            var uri = new Uri(scope.HubLeafUrls[i]);
            if (uri.Port == link.Port && Addresses(uri.Host).Any(a => a.Equals(ip)))
            {
                return (i, link);
            }
        }

        return (-1, null);
    }

    private IPAddress[] Addresses(string host)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            return [Normal(literal)];
        }

        var now = clock.GetUtcNow();
        if (resolved.TryGetValue(host, out var known) && now - known.At < Refresh)
        {
            return known.Addresses;
        }

        IPAddress[] addresses;
        try
        {
            addresses = [.. Dns.GetHostAddresses(host).Select(Normal)];
        }
        catch (SocketException)
        {
            addresses = known.Addresses ?? [];
        }

        resolved[host] = (addresses, now);
        return addresses;
    }

    private static IPAddress Normal(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
