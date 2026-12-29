namespace Thalmesh.Agent.Crypto;

/// <summary>What a roster change means for the agent's outbox.</summary>
public interface IRosterEvents
{
    /// <summary>A node published a new epoch key: its sign of life (contracts 3.4).</summary>
    Task SignOfLifeAsync(string scope, string node);

    /// <summary>A node's identity key is revoked: mail queued for it is dropped (contracts 1.8). Once per node and key.</summary>
    Task RemovedAsync(string scope, string node);

    /// <summary>
    /// Every node of scope whose identity key is revoked now, after each reload and before <see cref="RemovedAsync"/>:
    /// mail added for them from now on is dropped too.
    /// </summary>
    Task RevokedNowAsync(string scope, IReadOnlySet<string> nodes) => Task.CompletedTask;
}
