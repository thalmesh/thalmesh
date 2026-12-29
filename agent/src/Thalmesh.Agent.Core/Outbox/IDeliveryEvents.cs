namespace Thalmesh.Agent.Outbox;

/// <summary>Receives every phase change of a sent envelope (published, acked, expired, dropped).</summary>
public interface IDeliveryEvents
{
    /// <summary>Called inside the outbox's gate; must not block.</summary>
    void OnChange(DeliveryEvent change);
}
