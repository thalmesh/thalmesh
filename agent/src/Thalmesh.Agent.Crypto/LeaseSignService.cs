using Google.Protobuf;
using Thalmesh.Agent.Nats;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The agent's side of local.v1.ctl.lease.sign (contracts 3.3): the hub service on this host sends a LeaseRecord
/// and gets back the SignedRecord, signed by this node's identity key through the identity library's LeaseSigner,
/// which signs only a lease of this node's scope with this node as holder, for a role its NodeRecord allows, with
/// renewed_at from this node's clock. Only the role hub is signed here; other roles go through role.hold (2.4). Only the local user hub may ask: the node server lets no other client publish
/// the subject, and the agent answers only reply subjects under _INBOX_hub. A refusal is an empty reply.
/// </summary>
public sealed class LeaseSignService(IdentityRosters rosters, IReadOnlyDictionary<string, ScopeKeys> keys, IReadOnlyDictionary<string, string> nodeIds, TimeProvider clock)
{
    /// <summary>The only client allowed to ask.</summary>
    public const string HubClient = "hub";

    /// <summary>The hubs' own role, the only one signed here.</summary>
    public const string HubRole = "hub";

    /// <summary>Leases refused so far.</summary>
    public long Refused => Interlocked.Read(ref refused);

    private long refused;

    /// <summary>The bridge handler for local.v1.ctl.lease.sign.</summary>
    public LocalHandler Handler => new(Subjects.LocalCtlLeaseSign, "_INBOX_" + HubClient + ".", (request, _) => Task.FromResult(Sign(request)));

    /// <summary>Signs a serialized LeaseRecord; an empty result means refused.</summary>
    public byte[] Sign(byte[] request)
    {
        try
        {
            var lease = LeaseRecord.Parser.ParseFrom(request);
            if (!keys.TryGetValue(lease.Scope, out var own) || !nodeIds.TryGetValue(lease.Scope, out var node) || rosters.Verified(lease.Scope) is not { } roster)
            {
                throw new LeaseRefusedException(LeaseRefusal.OtherScope);
            }

            if (lease.Role != HubRole)
            {
                throw new LeaseRefusedException(LeaseRefusal.RoleNotAllowed);
            }

            var signer = new LeaseSigner(own.Signer, lease.Scope, node, () => clock.GetUtcNow().ToUnixTimeMilliseconds());
            return signer.Sign(lease, roster).ToByteArray();
        }
        catch (Exception e) when (e is LeaseRefusedException or InvalidProtocolBufferException)
        {
            Interlocked.Increment(ref refused);
            return [];
        }
    }
}
