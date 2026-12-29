using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The evaluated state of one scope's copy, kept in memory and updated per stored record (contracts 3.3: a store
/// caches it instead of rebuilding it under the write lock): the named keys, the per-signer counts, the keys root
/// revocations target, and each node's number of epoch records. Root revocations are evaluated again only after a
/// pass that stored one, or a NodeRecord one of them targets (their field checks read it); the whole state is rebuilt
/// at start and after a purge. Used under the scope's offer gate only.
/// </summary>
internal sealed class CopyState
{
    private readonly RootKey root;
    private readonly HashSet<KeyId> rootTargets = [];
    private readonly Dictionary<string, int> epochs = new(StringComparer.Ordinal);
    private bool reevaluate;

    private CopyState(RootKey root, IReadOnlyList<SignedRecord> stored, long now)
    {
        this.root = root;
        Named = NamedKeys.From(root, stored, now);
        Cap = new SignerCap(root, stored);
        foreach (var record in stored)
        {
            Count(record);
        }
    }

    /// <summary>The keys the stored records name, and the root-revoked ones.</summary>
    public NamedKeys Named { get; private set; }

    /// <summary>The per-signer bounds, counted over what is stored.</summary>
    public SignerCap Cap { get; }

    /// <summary>Set when root revocations changed since the last purge: what those keys signed is to go.</summary>
    public bool PurgeDue { get; set; }

    /// <summary>Whether some node holds more epoch records than a copy keeps.</summary>
    public bool Crowded => epochs.Values.Any(n => n > RosterRecordKey.EpochsKept);

    /// <summary>
    /// The state of stored, built in full (one evaluation when a root revocation is stored). purgeDue: whether what
    /// root-revoked keys signed may still be stored (at start; not after a purge).
    /// </summary>
    public static CopyState Build(RootKey root, IReadOnlyList<SignedRecord> stored, long now, bool purgeDue) =>
        new(root, stored, now) { PurgeDue = purgeDue };

    /// <summary>Takes in a record just stored; all records holds it already.</summary>
    public void Added(SignedRecord record, Func<IReadOnlyList<SignedRecord>> all)
    {
        Count(record);
        if (!NamedKeys.SignedBy(record, root.PublicKey.KeyId) && record.Type != RecordType.Node)
        {
            return;
        }

        switch (record.Type)
        {
            // Which admins have a well-formed root-signed record (A2, before the shared nats_user rule) decides whose
            // NodeRecords a root revocation's V4 reads, so an AdminRecord re-checks root revocations. A ScopeRecord
            // cannot change them; it re-checks only to stay on the safe side.
            case RecordType.Admin:
                if (!Named.RootRevoked.Contains(KeyOf(AdminRecord.Parser.ParseFrom(record.Record).AdminPublicKey)))
                {
                    Named = NamedKeys.From(root, all(), Named.RootRevoked);
                }

                reevaluate |= rootTargets.Count > 0;
                break;
            case RecordType.Scope:
                reevaluate |= rootTargets.Count > 0;
                break;
            case RecordType.Node when Named.Admins.Keys.Any(a => NamedKeys.SignedBy(record, a)):
                var node = NodeRecord.Parser.ParseFrom(record.Record);
                var parsed = IdentityPublicKey.TryParse(node.IdentityPublicKey.Span, out var identity);
                if (parsed)
                {
                    (Named.Nodes.TryGetValue(node.NodeId, out var keys) ? keys : Named.Nodes[node.NodeId] = [])[identity.KeyId] = identity;
                }

                // V4 matches a revocation against the NodeRecord's key_id field; N2 (key_id = the key's id) is the
                // loader's check, not this one's, so both ids trigger.
                reevaluate |= (parsed && rootTargets.Contains(identity.KeyId))
                    || (KeyId.TryFromBytes(node.KeyId.Span, out var claimed) && rootTargets.Contains(claimed));
                break;
            case RecordType.Revocation:
                reevaluate = true;
                break;
        }
    }

    /// <summary>
    /// After a pass of stores: a root revocation's field checks (V2-V4) read the stored set, so when one was stored, or
    /// a NodeRecord one targets, they are evaluated again (once per pass), and the named keys with them when the
    /// root-revoked set changed.
    /// </summary>
    public void Settle(IReadOnlyList<SignedRecord> all, long now)
    {
        if (!reevaluate)
        {
            return;
        }

        reevaluate = false;
        var revoked = NamedKeys.CountingRootRevocations(root, all, now);
        if (!revoked.SetEquals(Named.RootRevoked))
        {
            Named = NamedKeys.From(root, all, revoked);
            PurgeDue = true;
        }
    }

    private void Count(SignedRecord record)
    {
        if (record.Type == RecordType.EpochKey)
        {
            var node = EpochKeyRecord.Parser.ParseFrom(record.Record).NodeId;
            epochs[node] = epochs.GetValueOrDefault(node) + 1;
        }
        else if (record.Type == RecordType.Revocation && NamedKeys.SignedBy(record, root.PublicKey.KeyId)
            && KeyId.TryFromBytes(RevocationRecord.Parser.ParseFrom(record.Record).KeyId.Span, out var target))
        {
            rootTargets.Add(target);
        }
    }

    private static KeyId KeyOf(Google.Protobuf.ByteString raw) =>
        IdentityPublicKey.TryParse(raw.Span, out var key) ? key.KeyId : default;
}
