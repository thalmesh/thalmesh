namespace Thalmesh.Hub.Config;

/// <summary>Server-wide JetStream storage limits, as nats-server sizes (e.g. "4G").</summary>
public sealed record ServerLimits
{
    /// <summary>File store limit.</summary>
    public string? MaxFile { get; init; }

    /// <summary>Memory store limit.</summary>
    public string? MaxMemory { get; init; }
}
