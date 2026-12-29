using System.Net;
using System.Text.RegularExpressions;
using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Config;

/// <summary>Checks hub settings before rendering.</summary>
internal static partial class SettingsValidation
{
    public static void Validate(HubSettings s)
    {
        if (!NameRe().IsMatch(s.ServerName))
        {
            throw Bad($"server_name \"{s.ServerName}\" is not valid");
        }

        if (s.PingInterval is not null && !DurationRe().IsMatch(s.PingInterval))
        {
            throw Bad($"ping_interval \"{s.PingInterval}\" is not a duration");
        }

        Loopback("listen", s.Listen);
        if (s.Monitor is not null)
        {
            Loopback("monitor", s.Monitor);
        }

        HostPort("leaf_listen", s.LeafListen);
        HostPort("leaf_advertise", s.LeafAdvertise);
        if (s.Tls is null)
        {
            Loopback("leaf_listen without tls", s.LeafListen);
        }

        if (s.WebSocket is not null)
        {
            HostPort("websocket listen", s.WebSocket.Listen);
            if (s.Tls is null)
            {
                Loopback("websocket listen without tls", s.WebSocket.Listen);
            }
        }

        if (string.IsNullOrEmpty(s.StoreDir))
        {
            throw Bad("store_dir is required");
        }

        Sizes(s.Limits.MaxFile, s.Limits.MaxMemory);
        if (!NKeys.IsUserPublicKey(s.SystemUser) || s.Scopes.Any(x => x.ServiceUser == s.SystemUser || x.StateUser == s.SystemUser))
        {
            throw Bad("system_user must be a user NKEY of its own");
        }

        if (s.Scopes.Count == 0)
        {
            throw Bad("no scopes: a hub server carries at least one");
        }

        ValidateScopes(s.Scopes);
    }

    private static void ValidateScopes(IReadOnlyList<ScopeSettings> scopes)
    {
        var seen = new HashSet<string>();
        var accounts = scopes.Select(x => x.Scope).ToHashSet();
        foreach (var sc in scopes)
        {
            if (accounts.Contains(HubConfigRenderer.HubAccount(sc.Scope)))
            {
                throw Bad($"scope {sc.Scope}: its hub account {HubConfigRenderer.HubAccount(sc.Scope)} collides with a configured scope");
            }

            if (!Tokens.IsScope(sc.Scope) || !seen.Add(sc.Scope))
            {
                throw Bad($"scope \"{sc.Scope}\" is not valid or listed twice");
            }

            if (!NKeys.IsUserPublicKey(sc.ServiceUser))
            {
                throw Bad($"scope {sc.Scope}: service_user is not a user NKEY");
            }

            if (!NKeys.IsUserPublicKey(sc.StateUser) || sc.StateUser == sc.ServiceUser)
            {
                throw Bad($"scope {sc.Scope}: state_user must be a user NKEY other than service_user");
            }

            if (sc.Limits.MaxStreams < 0 || sc.Limits.MaxConsumers < 0)
            {
                throw Bad($"scope {sc.Scope}: negative limit");
            }

            Sizes(sc.Limits.MaxFile, sc.Limits.MaxMemory);
        }
    }

    private static void Sizes(params string?[] values)
    {
        foreach (var v in values)
        {
            if (v is not null && !SizeRe().IsMatch(v))
            {
                throw Bad($"size \"{v}\" is not valid (e.g. 512M, 4G)");
            }
        }
    }

    private static string HostPort(string what, string? addr)
    {
        var i = addr?.LastIndexOf(':') ?? -1;
        if (addr is null || i <= 0 || !ushort.TryParse(addr[(i + 1)..], out _))
        {
            throw Bad($"{what} \"{addr}\" is not host:port");
        }

        return addr[..i].Trim('[', ']');
    }

    private static void Loopback(string what, string? addr)
    {
        var host = HostPort(what, addr);
        if (host == "localhost")
        {
            return;
        }

        if (!IPAddress.TryParse(host, out var ip) || !IPAddress.IsLoopback(ip))
        {
            throw Bad($"{what} \"{addr}\" must be on a loopback address");
        }
    }

    private static InvalidDataException Bad(string m) => new(m);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,63}\z")]
    private static partial Regex NameRe();

    [GeneratedRegex(@"^[0-9]+[KMGT]?B?\z")]
    private static partial Regex SizeRe();

    [GeneratedRegex(@"^[0-9]+(ms|s|m)\z")]
    private static partial Regex DurationRe();
}
