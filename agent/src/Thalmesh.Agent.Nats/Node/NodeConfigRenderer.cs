using System.Security.Cryptography;
using System.Text;
using Thalmesh.Messaging;

namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// Renders the node's own nats-server config (contracts 3.1, 2.1): loopback listeners only; JetStream domain
/// n-&lt;node&gt; with sync_interval always; account AGENT for the agent's buckets (its only user is the agent, no
/// exports, imports or leaf); account LOCAL for the agent (everything) and the local clients (only the
/// LOCAL API: send, ctl, events, their own reply prefix and their own LOCAL_IN durables); one account per scope with
/// the agent's user, leafed to that scope's hubs in order with the node's nkey; short pings. Pure: settings in,
/// text out; anything unsafe is refused with an <see cref="ArgumentException"/>.
/// </summary>
public static class NodeConfigRenderer
{
    /// <summary>
    /// Renders the config. Every scope's remote has its full hub list in order with no_randomize (contracts 3.1).
    /// alternate picks, per scope, the second spelling of that same list (each URL with a trailing "/"):
    /// nats-server keys a remote by its URL text, so a reload that flips the spelling replaces the remote, which
    /// then connects to the first URL again. That is the whole fail-back, one reload and one disconnect; the list
    /// itself never changes.
    /// </summary>
    public static string Render(NodeServerSettings s, Func<string, bool>? alternate = null)
    {
        Validate(s);
        var b = new StringBuilder();
        b.Append("server_name: ").Append(Q("node-" + s.Node)).Append('\n');
        b.Append("server_tags: [").Append(Q(PermissionsTag(s))).Append("]\n");
        b.Append("listen: ").Append(Q(s.Listen)).Append('\n');
        b.Append("http: ").Append(Q(s.Monitor)).Append('\n');
        b.Append("pid_file: ").Append(Q(s.PidFile)).Append('\n');
        b.Append("ping_interval: \"5s\"\nping_max: 2\n");
        b.Append("jetstream { store_dir: ").Append(Q(s.StoreDir)).Append(", domain: ").Append(Q("n-" + s.Node)).Append(", sync_interval: \"always\" }\n");
        b.Append("accounts {\n  AGENT { jetstream: enabled, users: [ { nkey: ").Append(Q(s.AgentStateNKey)).Append(" } ] }\n");
        b.Append("  LOCAL {\n    jetstream: enabled\n    users: [\n");
        b.Append("      { nkey: ").Append(Q(s.AgentNKey)).Append(" }\n");
        b.Append(ClientUsers(s));
        b.Append("    ]\n  }\n");
        foreach (var scope in s.Scopes)
        {
            b.Append("  ").Append(Q(scope.Scope)).Append(" { users: [ { nkey: ").Append(Q(scope.AgentNKey)).Append(" } ] }\n");
        }

        b.Append("}\nleafnodes {\n  reconnect: \"2s\"\n  remotes: [\n");
        foreach (var scope in s.Scopes)
        {
            var urls = alternate?.Invoke(scope.Scope) == true ? scope.HubLeafUrls.Select(AlternateSpelling) : scope.HubLeafUrls;
            b.Append("    { urls: [").Append(string.Join(", ", urls.Select(Q))).Append("], account: ").Append(Q(scope.Scope));
            b.Append(", no_randomize: true");
            b.Append(", nkey: ").Append(Q(scope.LeafSeed));
            if (scope.CaFile is not null)
            {
                b.Append(", tls: { ca_file: ").Append(Q(scope.CaFile)).Append(" }");
            }

            b.Append(" }\n");
        }

        b.Append("  ]\n}\n");
        return b.ToString();
    }

    /// <summary>
    /// A tag that names the local clients and exactly the permissions the config gives them. The server shows it in
    /// /varz, which tells whether it runs with them (<see cref="ConfigInForce"/>).
    /// </summary>
    public static string PermissionsTag(NodeServerSettings s) =>
        "local-permissions-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ClientUsers(s))));

    private static string ClientUsers(NodeServerSettings s) =>
        string.Concat(s.Clients.Select(c => "      { nkey: " + Q(c.NKey) + ", permissions: " + ClientPermissions(c) + " }\n"));

    // The ctl subjects are listed one by one, never local.v1.ctl.>: the agent cannot tell who sent a request, so this
    // list is what keeps a client from taking a role it was not given (contracts 2.4).
    private static string ClientPermissions(LocalClientUser c)
    {
        var durables = new[] { c.Name }.Concat(c.Durables).ToList();
        var publish = new List<string>
        {
            "local.v1.out.>",
            Subjects.LocalCtlEnvelopeGet,
            Subjects.LocalCtlRosterGet,
            Subjects.LocalCtlStatus,
            Subjects.LocalCtlLeaseGet,
            "$JS.API.STREAM.INFO.LOCAL_IN",
        };
        if (c.Name == "hub")
        {
            // Only the hub service's client may ask the agent to sign a lease (contracts 3.3).
            publish.Add(Subjects.LocalCtlLeaseSign);
        }

        publish.AddRange((c.Roles ?? []).Select(r => Subjects.LocalCtlRoleHold(r.Scope, r.Role)));
        foreach (var d in durables)
        {
            publish.Add("$JS.API.CONSUMER.CREATE.LOCAL_IN." + d + ".>");
            publish.Add("$JS.API.CONSUMER.CREATE.LOCAL_IN." + d);
            publish.Add("$JS.API.CONSUMER.DURABLE.CREATE.LOCAL_IN." + d);
            publish.Add("$JS.API.CONSUMER.INFO.LOCAL_IN." + d);
            publish.Add("$JS.API.CONSUMER.MSG.NEXT.LOCAL_IN." + d);
            publish.Add("$JS.ACK.LOCAL_IN." + d + ".>");
        }

        var subscribe = new[] { "_INBOX_" + c.Name + ".>", "local.v1.evt.>" };
        return "{ publish: { allow: [" + string.Join(", ", publish.Select(Q)) + "] }, subscribe: { allow: ["
            + string.Join(", ", subscribe.Select(Q)) + "] } }";
    }

    private static void Validate(NodeServerSettings s)
    {
        Require(Tokens.IsValidName(s.Node), "node id");
        Require(IsLoopback(s.Listen) && IsLoopback(s.Monitor), "listen and monitor must be on loopback");
        Require(IsNKey(s.AgentNKey, 'U') && IsNKey(s.AgentStateNKey, 'U') && s.AgentNKey != s.AgentStateNKey, "agent nkeys");
        Require(s.Scopes.Count > 0 && s.Scopes.Select(x => x.Scope).Distinct().Count() == s.Scopes.Count, "scopes");
        var names = s.Clients.Select(c => c.Name).Concat(s.Clients.SelectMany(c => c.Durables)).ToList();
        Require(names.Distinct(StringComparer.Ordinal).Count() == names.Count, "client names and durables must all differ");
        foreach (var c in s.Clients)
        {
            Require(Tokens.IsValidName(c.Name) && c.Name != "agent" && c.Durables.All(Tokens.IsValidDurable) && IsNKey(c.NKey, 'U'), "client " + c.Name);
            var roles = c.Roles ?? [];
            Require(roles.Distinct().Count() == roles.Count, "roles of client " + c.Name + ": a role is listed twice");
            foreach (var r in roles)
            {
                Require(s.Scopes.Any(x => x.Scope == r.Scope) && Subjects.IsValidRole(r.Role) && r.Role != "hub", "role " + r.Scope + "/" + r.Role + " of client " + c.Name);
            }
        }

        foreach (var scope in s.Scopes)
        {
            Require(Subjects.IsValidScope(scope.Scope) && !scope.Scope.Equals("LOCAL", StringComparison.OrdinalIgnoreCase) && !scope.Scope.Equals("AGENT", StringComparison.OrdinalIgnoreCase), "scope " + scope.Scope);
            Require(IsNKey(scope.AgentNKey, 'U') && IsUserSeed(scope.LeafSeed), "keys of scope " + scope.Scope);
            Require(scope.HubLeafUrls.Count > 0, "hub URLs of scope " + scope.Scope);
            Require(scope.HubLeafUrls.Select(u => u.TrimEnd('/')).Distinct().Count() == scope.HubLeafUrls.Count, "duplicate hub URL in scope " + scope.Scope);
            foreach (var url in scope.HubLeafUrls)
            {
                // Configured without a trailing "/": that spelling is kept for the fail-back flip.
                var parsed = Uri.TryCreate(url, UriKind.Absolute, out var uri);
                Require(parsed && !url.EndsWith('/') && uri!.AbsolutePath == "/", "leaf URL " + url);
                Require(uri!.Scheme is "nats-leaf" or "tls", "leaf URL scheme " + url);
                Require(uri.IsLoopback || scope.CaFile is not null, "a hub that is not on loopback needs TLS with a CA file: " + url);
            }
        }
    }

    /// <summary>The second spelling of a hub URL: the same URL with a trailing "/".</summary>
    public static string AlternateSpelling(string url) => url.TrimEnd('/') + "/";

    private static bool IsLoopback(string hostPort) =>
        hostPort.StartsWith("127.0.0.1:", StringComparison.Ordinal) || hostPort.StartsWith("[::1]:", StringComparison.Ordinal);

    private static bool IsNKey(string? key, char prefix) =>
        key is not null && key.Length == 56 && key[0] == prefix && key.All(ch => ch is (>= 'A' and <= 'Z') or (>= '2' and <= '7'));

    // A user seed: "SU" and 56 more base32 characters.
    private static bool IsUserSeed(string? seed) =>
        seed is not null && seed.Length == 58 && seed.StartsWith("SU", StringComparison.Ordinal) && seed.All(ch => ch is (>= 'A' and <= 'Z') or (>= '2' and <= '7'));

    private static void Require(bool ok, string what)
    {
        if (!ok)
        {
            throw new ArgumentException("node server config: bad " + what);
        }
    }

    private static string Q(string value)
    {
        if (value.Any(ch => ch is '"' or '\\' or '\n' or '\r'))
        {
            throw new ArgumentException("node server config: value with a quote, backslash or newline");
        }

        return "\"" + value + "\"";
    }
}
