namespace Thalmesh.Agent.Nats.Node;

/// <summary>The node server's current leaf connections.</summary>
public interface ILeafStatus
{
    /// <summary>The leafs now; empty when the monitor does not answer.</summary>
    Task<IReadOnlyList<LeafLink>> GetAsync(CancellationToken ct);
}
