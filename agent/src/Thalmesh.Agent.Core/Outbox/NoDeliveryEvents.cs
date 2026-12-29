namespace Thalmesh.Agent.Outbox;

/// <summary>Discards delivery events.</summary>
public sealed class NoDeliveryEvents : IDeliveryEvents
{
    /// <summary>The shared instance.</summary>
    public static readonly NoDeliveryEvents Instance = new();

    /// <inheritdoc/>
    public void OnChange(DeliveryEvent change)
    {
    }
}
