namespace Thalmesh.Agent.Host;

/// <summary>One hub in a scope file: its node id and the leaf URLs of its signed NodeRecord.</summary>
public sealed record ScopeFileHub
{
    /// <summary>The hub's node id.</summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>Its leaf URLs; the agent dials the first.</summary>
    public List<string> HubLeafUrls { get; set; } = [];
}
