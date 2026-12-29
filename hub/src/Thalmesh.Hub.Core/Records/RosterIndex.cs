using System.Collections.Immutable;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// Lookups over a state's stored records, kept up to date per added record so no rule scans the whole roster:
/// the NodeRecords carrying each identity key, the field projections of those NodeRecords (so a revocation's field
/// check costs one lookup, however many records carry its key), how many NodeRecords, revocations and claims each signer has
/// stored, and every NATS user an AdminRecord names.
/// </summary>
internal sealed class RosterIndex
{
    // The lists are never changed in place: a clone shares them, and an add replaces the one list it changes.
    private readonly Dictionary<string, NodeRecord[]> nodesByKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ImmutableHashSet<(string NodeId, string Mailbox, string NatsUser)>> projectionsByKey =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> nodesBySigner = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> revocationsBySigner = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> claimsBySigner = new(StringComparer.Ordinal);

    private readonly HashSet<string> adminUsers = new(StringComparer.Ordinal);

    /// <summary>The hex key ids that some stored NodeRecord names.</summary>
    public IEnumerable<string> NodeKeys => nodesByKey.Keys;

    public void AddNode(NodeRecord n, SignedRecord s)
    {
        var key = RosterState.Hex(n.KeyId);
        nodesByKey[key] = nodesByKey.TryGetValue(key, out var list) ? [.. list, n] : [n];
        var projections = projectionsByKey.GetValueOrDefault(key, []);
        for (var mask = 0; mask < 8; mask++)
        {
            projections = projections.Add(Project(n, mask));
        }

        projectionsByKey[key] = projections;
        Count(nodesBySigner, RosterState.Hex(s.Signature.KeyId));
    }

    public void AddAdmin(AdminRecord a) => adminUsers.Add(a.NatsUser);

    public void AddRevocation(SignedRecord s) => Count(revocationsBySigner, RosterState.Hex(s.Signature.KeyId));

    public void AddClaim(SignedRecord s) => Count(claimsBySigner, RosterState.Hex(s.Signature.KeyId));

    public void RemoveClaim(SignedRecord s) => claimsBySigner[RosterState.Hex(s.Signature.KeyId)]--;

    /// <summary>The stored NodeRecords that carry an identity key.</summary>
    public IReadOnlyList<NodeRecord> Carriers(string keyIdHex) => nodesByKey.TryGetValue(keyIdHex, out var list) ? list : [];

    /// <summary>
    /// V4 for a revocation of a key: true when no stored NodeRecord carries the key, or when the revocation's non-empty
    /// fields (node id, mailbox, NATS user) all equal those of one NodeRecord that carries it. One lookup: the record's
    /// projection onto the fields the revocation names is stored for every subset of fields.
    /// </summary>
    public bool FieldsMatch(RevocationRecord r) =>
        !projectionsByKey.TryGetValue(RosterState.Hex(r.KeyId), out var projections)
        || projections.Contains((r.NodeId, r.Mailbox, r.NatsUser));

    /// <summary>True when any stored AdminRecord, reissued or superseded, names the NATS user.</summary>
    public bool IsAdminUser(string nkey) => adminUsers.Contains(nkey);

    public int NodeRecordsBy(string signer) => nodesBySigner.GetValueOrDefault(signer);

    public int RevocationsBy(string signer) => revocationsBySigner.GetValueOrDefault(signer);

    public int ClaimsBy(string signer) => claimsBySigner.GetValueOrDefault(signer);

    public RosterIndex Clone()
    {
        var c = new RosterIndex();
        foreach (var (k, v) in nodesByKey)
        {
            c.nodesByKey[k] = v;
        }

        foreach (var (k, v) in projectionsByKey)
        {
            c.projectionsByKey[k] = v;
        }

        foreach (var (k, v) in nodesBySigner)
        {
            c.nodesBySigner[k] = v;
        }

        foreach (var (k, v) in revocationsBySigner)
        {
            c.revocationsBySigner[k] = v;
        }

        foreach (var (k, v) in claimsBySigner)
        {
            c.claimsBySigner[k] = v;
        }

        c.adminUsers.UnionWith(adminUsers);
        return c;
    }

    // A NodeRecord's fields where mask has a bit (1 node id, 2 mailbox, 4 NATS user), the others empty: it equals a
    // revocation's (node id, mailbox, NATS user) exactly when the revocation names those fields and they match.
    private static (string, string, string) Project(NodeRecord n, int mask) =>
        ((mask & 1) != 0 ? n.NodeId : "", (mask & 2) != 0 ? n.Mailbox : "", (mask & 4) != 0 ? n.NatsUser : "");

    private static void Count(Dictionary<string, int> counts, string signer) => counts[signer] = counts.GetValueOrDefault(signer) + 1;
}
