namespace Thalmesh.Hub.Config;

/// <summary>The app listener.</summary>
public sealed record WebSocketSettings
{
    /// <summary>host:port to listen on.</summary>
    public required string Listen { get; init; }

    /// <summary>host:port advertised to apps, optional.</summary>
    public string? Advertise { get; init; }
}
