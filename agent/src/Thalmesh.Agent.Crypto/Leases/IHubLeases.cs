using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>The hub service's lease API of one scope (contracts 3.3), on whichever hub the node's leaf is on.</summary>
public interface IHubLeases
{
    /// <summary>The lease record a hub stores for role (empty: none), or null when no hub answered.</summary>
    Task<byte[]?> GetAsync(string role, CancellationToken ct);

    /// <summary>Submits a signed lease; null when no hub answered, which does not mean that it was not stored.</summary>
    Task<PutResult?> PutAsync(SignedRecord lease, CancellationToken ct);
}
