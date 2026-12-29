namespace Thalmesh.Hub.Service;

/// <summary>Where the hub service reaches its host's node agent: the node server's LOCAL account as the user hub.</summary>
public sealed record LocalAgentOptions
{
    /// <summary>The node server's client URL (loopback).</summary>
    public required string Url { get; init; }

    /// <summary>The seed file of the local user hub, mode 0600.</summary>
    public required string SeedFile { get; init; }
}
