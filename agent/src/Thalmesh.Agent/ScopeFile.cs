namespace Thalmesh.Agent.Host;

/// <summary>
/// The scope config that a completed pairing writes (thalmesh-id join --complete): &lt;state&gt;/scopes/&lt;scope&gt;.json
/// with the root anchor, this device's ids and the hubs from signed records (contracts 1.7 step 6).
/// </summary>
public sealed record ScopeFile
{
    /// <summary>The scope id.</summary>
    public string Scope { get; set; } = string.Empty;

    /// <summary>The scope root's public key, hex.</summary>
    public string RootPublicKey { get; set; } = string.Empty;

    /// <summary>This device's node id in the scope.</summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>"node" or "app".</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>This device's mailbox id.</summary>
    public string Mailbox { get; set; } = string.Empty;

    /// <summary>The hub CA's file name, relative to this file's folder; empty when the bundle carried none.</summary>
    public string? CaFile { get; set; }

    /// <summary>The hubs in the ScopeRecord's order, each with its signed leaf URLs.</summary>
    public List<ScopeFileHub> Hubs { get; set; } = [];
}
