using Thalmesh.Hub.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The valid roster of a scope from its ROSTER bucket: valid nodes (key and signer unrevoked, signer a valid admin),
/// valid admins with a NATS user, the mailboxes of nodes whose key is revoked, and the ScopeRecord's hub order. Every stored
/// record passed the verifier's shape checks, so the snapshot always renders.
/// </summary>
public sealed class StoredRosterSource : IRosterSource
{
    private readonly IReadOnlyDictionary<string, (RosterStore Store, IRecordVerifier Verifier)> scopes;

    /// <summary>Creates a source over each scope's store and verifier.</summary>
    public StoredRosterSource(IReadOnlyDictionary<string, (RosterStore Store, IRecordVerifier Verifier)> scopes)
    {
        this.scopes = scopes;
    }

    /// <inheritdoc />
    public async Task<RosterSnapshot> SnapshotAsync(string scope, CancellationToken ct = default)
    {
        var (store, verifier) = scopes[scope];
        return ToSnapshot(scope, await store.StateAsync(ct));
    }

    /// <summary>
    /// Maps a roster state to the hub's snapshot. Records that collide with an earlier one (same mailbox or nkey,
    /// possible when validity changed after they were stored), or whose mailbox equals an admin key id, are left
    /// out, so the snapshot always renders and no node shares an admin's reply prefix. Which mailboxes are marked for
    /// purging follows from the revoked key and its NodeRecord, never from the mailbox a revocation names.
    /// </summary>
    public static RosterSnapshot ToSnapshot(string scope, RosterState state)
    {
        // A mailbox equal to an admin key id would give the node the admin's reply prefix _INBOX_<key id>: never.
        var mailboxes = new HashSet<string>(state.Admins.Keys, StringComparer.Ordinal);
        var keys = new HashSet<string>();
        var nodes = new List<NodeView>();
        // Only nodes and apps are users, and only with a real nkey (the roster rules check the pattern alone).
        var users = state.ValidNodes().Where(n => n.Kind is Messaging.V1.DeviceKind.Node or Messaging.V1.DeviceKind.App
            && Roster.NKeys.IsUserPublicKey(n.NatsUser));
        foreach (var n in users.OrderBy(n => n.EnrolledAtUnixMs).ThenBy(n => n.NodeId, StringComparer.Ordinal))
        {
            var peer = n.PeerNatsUser.Length > 0 && Roster.NKeys.IsUserPublicKey(n.PeerNatsUser) ? n.PeerNatsUser : null;
            if (mailboxes.Add(n.Mailbox) && keys.Add(n.NatsUser) && (peer is null || keys.Add(peer)))
            {
                nodes.Add(View(n));
            }
        }

        var admins = new List<AdminView>();
        foreach (var id in state.Admins.Keys.Order(StringComparer.Ordinal))
        {
            if (state.ValidAdmin(id) is { NatsUser.Length: > 0 } a && Roster.NKeys.IsUserPublicKey(a.NatsUser) && keys.Add(a.NatsUser))
            {
                admins.Add(new AdminView { KeyId = id, NatsUser = a.NatsUser });
            }
        }

        return new RosterSnapshot
        {
            Scope = scope,
            Nodes = nodes.OrderBy(n => n.Id, StringComparer.Ordinal).ToList(),
            Admins = admins,
            RevokedMail = RevokedMail(state),
            Hubs = state.Scope?.Hubs.ToList() ?? [],
        };
    }

    // Keyed by identity key (1.8): a node's mail goes only when it has no valid NodeRecord and the key of its latest
    // NodeRecord among those signed by a valid admin is revoked; a record from a revoked or rogue signer never decides.
    private static Dictionary<string, string> RevokedMail(RosterState state)
    {
        var drop = new Dictionary<string, string>(StringComparer.Ordinal);
        var byValidAdmins = state.AllNodeRecords.Where(n => state.SignerValid(n.Signed, rootAllowed: false));
        foreach (var g in byValidAdmins.GroupBy(n => n.Record.NodeId, StringComparer.Ordinal).Where(g => state.ValidNode(g.Key) is null))
        {
            var latest = g.Max(n => n.Record.EnrolledAtUnixMs);
            foreach (var n in g.Where(n => n.Record.EnrolledAtUnixMs == latest && n.Record.Mailbox.Length > 0))
            {
                var key = RosterState.Hex(n.Record.KeyId);
                if (state.IsRevoked(key))
                {
                    drop[n.Record.Mailbox] = $"{n.Record.NodeId}.{key}";
                }
            }
        }

        return drop;
    }

    private static NodeView View(NodeRecord n) => new()
    {
        Id = n.NodeId,
        Kind = n.Kind == Messaging.V1.DeviceKind.App ? Roster.DeviceKind.App : Roster.DeviceKind.Node,
        Mailbox = n.Mailbox,
        NKey = n.NatsUser,
        Roles = n.RolesAllowed.ToList(),
        LeafUrls = n.HubLeafUrls.ToList(),
        AppUrls = n.AppWebsocketUrls.ToList(),
        PeerNatsUser = n.PeerNatsUser.Length > 0 && Roster.NKeys.IsUserPublicKey(n.PeerNatsUser) ? n.PeerNatsUser : null,
    };
}
