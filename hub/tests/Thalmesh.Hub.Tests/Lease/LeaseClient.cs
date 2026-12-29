using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>A peer lease client with the links it owns, closed together.</summary>
internal sealed record LeaseClient(WssPeerLeases Leases, PeerLinks Links) : IAsyncDisposable
{
    public Task<PeerLeaseSnapshot> GetAsync() => Leases.GetAsync();

    public Task<PutTally> PutAsync(SignedRecord lease) => Leases.PutAsync(lease);

    public ValueTask DisposeAsync() => Links.DisposeAsync();
}
