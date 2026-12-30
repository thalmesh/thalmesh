using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// Lookups over a state's stored records, kept up to date per added record so no rule scans the whole roster:
/// the NodeRecords carrying each identity key, how many NodeRecords, revocations and claims each signer has stored, and
/// every NATS user an AdminRecord names.
/// </summary>
internal sealed class RosterIndex
{
    // The lists are never changed in place: a clone shares them, and an add replaces the one list it changes.
    private readonly Dictionary<string, NodeRecord[]> nodesByKey = new(StringComparer.Ordinal);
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
        Count(nodesBySigner, RosterState.Hex(s.Signature.KeyId));
    }

    public void AddAdmin(AdminRecord a) => adminUsers.Add(a.NatsUser);

    public void AddRevocation(SignedRecord s) => Count(revocationsBySigner, RosterState.Hex(s.Signature.KeyId));

    public void AddClaim(SignedRecord s) => Count(claimsBySigner, RosterState.Hex(s.Signature.KeyId));

    public void RemoveClaim(SignedRecord s) => claimsBySigner[RosterState.Hex(s.Signature.KeyId)]--;

    /// <summary>The stored NodeRecords that carry an identity key.</summary>
    public IReadOnlyList<NodeRecord> Carriers(string keyIdHex) => nodesByKey.TryGetValue(keyIdHex, out var list) ? list : [];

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

    private static void Count(Dictionary<string, int> counts, string signer) => counts[signer] = counts.GetValueOrDefault(signer) + 1;
}
