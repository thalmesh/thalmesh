using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Crypto;

/// <summary>Roster changes applied to the outbox: a new epoch key kicks resends, a revoked node's mail is dropped.</summary>
public sealed class OutboxRosterEvents(OutboxSender outbox) : IRosterEvents
{
    /// <inheritdoc/>
    public Task SignOfLifeAsync(string scope, string node) => outbox.SignOfLifeAsync(scope, node);

    /// <inheritdoc/>
    public Task RemovedAsync(string scope, string node) => outbox.DropAddressedToAsync(scope, node, "revoked");

    /// <inheritdoc/>
    public Task RevokedNowAsync(string scope, IReadOnlySet<string> nodes) => outbox.SetRevokedAsync(scope, nodes);
}
