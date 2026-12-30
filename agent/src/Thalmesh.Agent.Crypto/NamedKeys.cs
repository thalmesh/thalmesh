using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The keys stored records name (contracts 3.3): the keys with a counting root revocation (one evaluation counts,
/// never the root's own key: nothing they signed can count again), admin keys from root-signed AdminRecords that are
/// not root-revoked, and per node id the identity keys from NodeRecords signed by one of those admin keys.
/// </summary>
internal sealed record NamedKeys(
    Dictionary<KeyId, IdentityPublicKey> Admins,
    Dictionary<string, Dictionary<KeyId, IdentityPublicKey>> Nodes,
    HashSet<KeyId> RootRevoked)
{
    /// <summary>Collects the named keys from stored records (whose signatures were checked when they were stored).</summary>
    public static NamedKeys From(RootKey root, IReadOnlyList<SignedRecord> stored, long nowUnixMs) =>
        From(root, stored, CountingRootRevocations(root, stored, nowUnixMs));

    /// <summary>Collects the named keys from stored records, given the keys with a counting root revocation.</summary>
    public static NamedKeys From(RootKey root, IReadOnlyList<SignedRecord> stored, HashSet<KeyId> rootRevoked)
    {
        var admins = new Dictionary<KeyId, IdentityPublicKey>();
        foreach (var record in stored.Where(r => r.Type == RecordType.Admin && SignedBy(r, root.PublicKey.KeyId)))
        {
            if (Key(AdminRecord.Parser.ParseFrom(record.Record).AdminPublicKey) is { } key && !rootRevoked.Contains(key.KeyId))
            {
                admins[key.KeyId] = key;
            }
        }

        var nodes = new Dictionary<string, Dictionary<KeyId, IdentityPublicKey>>(StringComparer.Ordinal);
        foreach (var record in stored.Where(r => r.Type == RecordType.Node && admins.Keys.Any(a => SignedBy(r, a))))
        {
            var node = NodeRecord.Parser.ParseFrom(record.Record);
            if (Key(node.IdentityPublicKey) is { } key)
            {
                (nodes.TryGetValue(node.NodeId, out var keys) ? keys : nodes[node.NodeId] = [])[key.KeyId] = key;
            }
        }

        return new NamedKeys(admins, nodes, rootRevoked);
    }

    /// <summary>Whether record's signer is signer.</summary>
    public static bool SignedBy(SignedRecord record, KeyId signer) =>
        record.Signature is not null && KeyId.TryFromBytes(record.Signature.KeyId.Span, out var id) && id == signer;

    /// <summary>
    /// The keys a counting root revocation revokes: the root's stored revocations, evaluated by the loader alone. A
    /// root revocation counts once it is well formed (V2-V4), whatever else is stored.
    /// </summary>
    public static HashSet<KeyId> CountingRootRevocations(RootKey root, IReadOnlyList<SignedRecord> stored, long now)
    {
        var rootSigned = stored.Where(r => r.Type == RecordType.Revocation && SignedBy(r, root.PublicKey.KeyId)).ToList();
        var revoked = new HashSet<KeyId>();
        foreach (var record in RosterLoader.Load(root, rootSigned, now).Roster.Revocations())
        {
            if (KeyId.TryFromBytes(record.KeyId.Span, out var key))
            {
                revoked.Add(key);
            }
        }

        return revoked;
    }

    private static IdentityPublicKey? Key(ByteString raw) => IdentityPublicKey.TryParse(raw.Span, out var key) ? key : null;
}
