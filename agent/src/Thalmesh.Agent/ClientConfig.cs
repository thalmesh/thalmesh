using System.Text.Json.Serialization;

namespace Thalmesh.Agent.Host;

/// <summary>
/// A local client program allowed on LOCAL: its name, its nkey public key and the further LOCAL_IN durables it uses,
/// each by its full name (host: host-in-&lt;scope&gt; and worker-in-&lt;scope&gt;). Without an nkey the agent creates
/// the client's seed, &lt;state&gt;/local/&lt;name&gt;.nk, for the client to read; with one, the client keeps its own.
/// Roles lists, per scope, the roles the client may take for this node (contracts 2.4); without it, none.
/// </summary>
public sealed record ClientConfig(string Name, [property: JsonPropertyName("nkey")] string? NKey = null, List<string>? Durables = null, Dictionary<string, List<string>>? Roles = null);
