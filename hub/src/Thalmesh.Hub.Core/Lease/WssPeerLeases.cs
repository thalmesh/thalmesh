using Google.Protobuf;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Lease;

/// <summary>
/// The scope's hubs for the hub-role lease, over <see cref="PeerLinks"/>. Every lease a hub returns is verified again
/// (a reply is not an integrity boundary): a lease whose holder no longer verifies is carried as void with its epoch,
/// a forged one is ignored. A hub that does not answer is simply not reachable this time.
/// </summary>
public sealed class WssPeerLeases : IPeerLeases
{
    private readonly string scope;
    private readonly IPeerRequests links;
    private readonly Func<RosterState> state;
    private readonly IRecordVerifier verifier;
    private readonly Action<string> log;

    /// <summary>Creates the peer view for one scope.</summary>
    public WssPeerLeases(string scope, IPeerRequests links, Func<RosterState> state, IRecordVerifier verifier, Action<string>? log = null)
    {
        this.scope = scope;
        this.links = links;
        this.state = state;
        this.verifier = verifier;
        this.log = log ?? (_ => { });
    }

    /// <inheritdoc />
    public async Task<PeerLeaseSnapshot> GetAsync(CancellationToken ct = default)
    {
        var views = new List<LeaseView>();
        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var request = new LeaseGet { Role = HubLeaseLoop.Role }.ToByteArray();
        // All hubs at once: a hub that does not answer costs one deadline, not one per hub ahead of the others (#59).
        foreach (var (hub, reply) in await AskAllAsync(HubApi.LeaseGet(scope), request, ct))
        {
            if (reply is null)
            {
                continue;
            }

            reachable.Add(hub);
            if (reply.Length > 0 && PeerLeaseView.From(reply, state(), scope, verifier) is { } view)
            {
                views.Add(view);
            }
        }

        return new PeerLeaseSnapshot(views, reachable);
    }

    /// <inheritdoc />
    public async Task<PutTally> PutAsync(SignedRecord lease, CancellationToken ct = default)
    {
        int accepted = 0, answered = 0;
        foreach (var (hub, reply) in await AskAllAsync(HubApi.LeasePut(scope), lease.ToByteArray(), ct))
        {
            if (reply is null)
            {
                continue;
            }

            answered++;
            var result = ParsePutResult(reply);
            if (result?.Ok == true)
            {
                accepted++;
            }
            else
            {
                log($"lease put refused by {hub}: {result?.Reason ?? "unreadable reply"}");
            }
        }

        return new PutTally(accepted, answered);
    }

    // Asks every hub in parallel; the answers come back in the roster's hub order.
    private async Task<(string Hub, byte[]? Reply)[]> AskAllAsync(string subject, byte[] data, CancellationToken ct)
    {
        var asks = links.Targets().Select(async t => (t.Hub, await links.RequestAsync(t.Conns, subject, data, ct)));
        return await Task.WhenAll(asks);
    }

    private static PutResult? ParsePutResult(byte[] reply)
    {
        try
        {
            return PutResult.Parser.ParseFrom(reply);
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }
    }
}
