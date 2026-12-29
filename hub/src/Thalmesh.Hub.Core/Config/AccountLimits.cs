namespace Thalmesh.Hub.Config;

/// <summary>A scope account's JetStream limits; null or zero means not set.</summary>
public sealed record AccountLimits
{
    /// <summary>File store limit.</summary>
    public string? MaxFile { get; init; }

    /// <summary>Memory store limit.</summary>
    public string? MaxMemory { get; init; }

    /// <summary>Most streams in the account.</summary>
    public int MaxStreams { get; init; }

    /// <summary>Most consumers in the account.</summary>
    public int MaxConsumers { get; init; }

    /// <summary>True when no limit is set.</summary>
    public bool IsEmpty => MaxFile is null && MaxMemory is null && MaxStreams == 0 && MaxConsumers == 0;
}
