using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// Every record a scope's ROSTER holds, conflicts and superseded versions included, and their evaluation by the
/// identity library's Load (SPEC 2.1). Storage is monotone and only checks a record on its own (contract 3.3); each
/// record's signature is verified once, when it is added, under the key the stored records name for its signer, and
/// the library evaluates the whole set from those <see cref="VerifiedRecord"/>s without checking signatures again.
/// The hub's own storage rules (signer bounds, the root revocation check at put) read the stored records through
/// <see cref="RosterIndex"/>. A state is built once per change and then only read: <see cref="Add"/> and
/// <see cref="RemoveReplaced"/> belong to the building, before the state is handed to any other thread.
/// </summary>
public sealed class RosterState
{
    private readonly string scopeId;
    private readonly byte[] rootPublicKey;
    private readonly string rootKeyId;
    private readonly TimeProvider clock;
    private readonly Lock evaluation = new();
    private readonly Lock rootRevocations = new(); // its own lock: a put asks for these and never waits for an evaluation
    private List<(SignedRecord Stored, VerifiedRecord Verified)> verified = [];
    private RosterIndex index = new();
    private HashSet<string>? byRoot;
    private ScopeRoster? evaluated;
    private long? evaluateAgainAtMs; // when the earliest epoch key that E3 found in the future stops being so

    /// <summary>Creates an empty state for a scope and its root public key (SEC1).</summary>
    public RosterState(string scope, byte[] rootPublicKey, TimeProvider? clock = null)
    {
        scopeId = scope;
        this.rootPublicKey = rootPublicKey;
        rootKeyId = Convert.ToHexStringLower(P256.KeyId(rootPublicKey));
        this.clock = clock ?? TimeProvider.System;
    }

    /// <summary>Every stored ScopeRecord.</summary>
    public List<(ScopeRecord Record, SignedRecord Signed)> ScopeRecords { get; } = [];

    /// <summary>
    /// The first stored AdminRecord of each admin key (hex key id), for its public key only: the library picks which
    /// record counts, and <see cref="ValidAdmin"/> returns it.
    /// </summary>
    public Dictionary<string, (AdminRecord Record, SignedRecord Signed)> Admins { get; } = [];

    /// <summary>NodeRecords stored under node.&lt;id&gt;.</summary>
    public Dictionary<string, (NodeRecord Record, SignedRecord Signed)> Nodes { get; } = [];

    /// <summary>Every other stored NodeRecord (conflicts, older and newer versions).</summary>
    public List<(NodeRecord Record, SignedRecord Signed)> ConflictNodes { get; } = [];

    /// <summary>Every stored EpochKeyRecord.</summary>
    public List<(EpochKeyRecord Record, SignedRecord Signed)> EpochRecords { get; } = [];

    /// <summary>Every stored RevocationRecord.</summary>
    public List<(RevocationRecord Record, SignedRecord Signed)> RevocationRecords { get; } = [];

    /// <summary>The stored NodeRecords that carry an identity key (hex key id), conflicts included.</summary>
    public IReadOnlyList<NodeRecord> NodeRecordsWithKey(string keyIdHex) => index.Carriers(keyIdHex);

    /// <summary>The hex key ids that some stored NodeRecord names.</summary>
    public IEnumerable<string> NodeKeys => index.NodeKeys;

    /// <summary>How many NodeRecords, RevocationRecords and SchedulerClaims a signer (hex key id) has stored.</summary>
    public (int Nodes, int Revocations, int Claims) StoredBy(string signer) =>
        (index.NodeRecordsBy(signer), index.RevocationsBy(signer), index.ClaimsBy(signer));

    /// <summary>Every stored NodeRecord.</summary>
    public IEnumerable<(NodeRecord Record, SignedRecord Signed)> AllNodeRecords => Nodes.Values.Concat(ConflictNodes);

    /// <summary>The scope's ScopeRecord (S4).</summary>
    public ScopeRecord? Scope => Roster.ScopeRecord;

    /// <summary>
    /// The evaluated roster (the identity library's view), evaluated once, by the first reader. Only E3 depends on
    /// time: the store refuses epoch keys from the future when they are put, but after the hub's clock steps back (or
    /// a restart with a corrected clock) a stored key can be from the future again. The first read after that key
    /// stops being from the future evaluates again.
    /// </summary>
    public ScopeRoster Roster
    {
        get
        {
            lock (evaluation)
            {
                if (evaluated is not null && evaluateAgainAtMs is { } at && clock.GetUtcNow().ToUnixTimeMilliseconds() >= at)
                {
                    evaluated = null;
                }

                return evaluated ??= Evaluate();
            }
        }
    }

    /// <summary>True when any stored AdminRecord names the NATS user, whether that record counts or not.</summary>
    public bool IsAdminUser(string nkey) => index.IsAdminUser(nkey);

    /// <summary>Lowercase hex.</summary>
    public static string Hex(ByteString b) => Convert.ToHexStringLower(b.Span);

    /// <summary>Adds a record stored under key, verifying its signature once; a record that does not decode is ignored.</summary>
    public void Add(string key, SignedRecord s)
    {
        evaluated = null;
        byRoot = null;
        try
        {
            AddDecoded(key.StartsWith("node.", StringComparison.Ordinal), s);
        }
        catch (InvalidProtocolBufferException)
        {
            return;
        }

        if (SignerKey(s) is { } signer && VerifiedRecord.TryVerify(s, signer, out var v))
        {
            verified.Add((s, v));
        }
    }

    /// <summary>A copy of the stored records and their verifications, to add to without touching this state.</summary>
    public RosterState Clone()
    {
        var c = new RosterState(scopeId, rootPublicKey, clock);
        c.ScopeRecords.AddRange(ScopeRecords);
        foreach (var (k, v) in Admins)
        {
            c.Admins[k] = v;
        }

        foreach (var (k, v) in Nodes)
        {
            c.Nodes[k] = v;
        }

        c.ConflictNodes.AddRange(ConflictNodes);
        c.EpochRecords.AddRange(EpochRecords);
        c.RevocationRecords.AddRange(RevocationRecords);
        c.index = index.Clone();
        c.verified = [.. verified];
        return c;
    }

    /// <summary>Drops a stored EpochKeyRecord or SchedulerClaim that a newer one under the same key replaced.</summary>
    public void RemoveReplaced(SignedRecord s)
    {
        evaluated = null;
        if (s.Type == RecordType.SchedulerClaim)
        {
            index.RemoveClaim(s);
        }

        EpochRecords.RemoveAll(e => e.Signed.Equals(s));
        verified.RemoveAll(v => v.Stored.Equals(s));
    }

    /// <summary>
    /// Marks the state as complete. Evaluation stays lazy (a put never waits for it): the first reader after a change
    /// runs the library's Load once, under the state's lock, so several threads can read it.
    /// </summary>
    public RosterState Freeze() => this;

    /// <summary>
    /// True when a root revocation whose fields match the NodeRecords carrying the key names it (permanent: nothing
    /// that key signs can count again, so the store refuses its records).
    /// </summary>
    public bool RootRevoked(string keyIdHex)
    {
        lock (rootRevocations)
        {
            return (byRoot ??= ByRoot()).Contains(keyIdHex);
        }
    }

    /// <summary>True when a counted revocation names the key.</summary>
    public bool IsRevoked(string keyIdHex) => TryKeyId(keyIdHex, out var id) && Roster.IsRevoked(id);

    /// <summary>The revoked key ids.</summary>
    public IReadOnlyCollection<string> RevokedKeys() => Roster.Revocations().Select(r => Hex(r.KeyId)).ToHashSet(StringComparer.Ordinal);

    /// <summary>True when the signer of a record is the root (if allowed) or a valid admin.</summary>
    public bool SignerValid(SignedRecord s, bool rootAllowed)
    {
        var signer = Hex(s.Signature.KeyId);
        return signer == rootKeyId ? rootAllowed : ValidAdmin(signer) is not null;
    }

    /// <summary>A valid admin's record (A1-A3), the one A2 keeps.</summary>
    public AdminRecord? ValidAdmin(string keyIdHex) =>
        TryKeyId(keyIdHex, out var id) && Roster.TryGetAdmin(id, out var a) ? a : null;

    /// <summary>A valid node (N1-N4).</summary>
    public NodeRecord? ValidNode(string nodeId) => Roster.TryGetNode(nodeId, out var n) ? n.Record : null;

    /// <summary>Every valid node, by node id.</summary>
    public IEnumerable<NodeRecord> ValidNodes() => Roster.Nodes().Select(n => n.Record);

    /// <summary>The revocations that count (V1-V4), one per revoked key.</summary>
    public IEnumerable<RevocationRecord> CountedRevocations() => Roster.Revocations();

    /// <summary>A valid node's current epoch key (E1-E3), or null.</summary>
    public RosterEpochKey? CurrentEpoch(string nodeId) => Roster.TryGetCurrentEpochKey(nodeId, out var k) ? k : null;

    private ScopeRoster Evaluate()
    {
        var root = new RootKey(scopeId, IdentityPublicKey.Parse(rootPublicKey));
        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        evaluateAgainAtMs = EarliestFutureEpoch(nowMs) is { } createdAt ? createdAt - RosterLoader.SkewMs : null;
        return RosterLoader.Load(root, [.. verified.Select(v => v.Verified)], nowMs).Roster;
    }

    // The smallest created_at of a stored epoch key that E3 rejects at nowMs as from the future, or null.
    private long? EarliestFutureEpoch(long nowMs)
    {
        long? earliest = null;
        foreach (var (e, _) in EpochRecords)
        {
            if (e.CreatedAtUnixMs > nowMs + RosterLoader.SkewMs && (earliest is null || e.CreatedAtUnixMs < earliest))
            {
                earliest = e.CreatedAtUnixMs;
            }
        }

        return earliest;
    }

    private static bool TryKeyId(string hex, out KeyId id)
    {
        id = default;
        return hex.Length == 32 && hex.All(Uri.IsHexDigit) && KeyId.TryFromBytes(Convert.FromHexString(hex), out id);
    }

    // The key the stored records name for a record's signer: the root, a stored admin key, or a stored node identity key.
    private IdentityPublicKey? SignerKey(SignedRecord s)
    {
        if (s.Signature is null)
        {
            return null;
        }

        var signer = Hex(s.Signature.KeyId);
        var point = signer == rootKeyId ? rootPublicKey
            : Admins.TryGetValue(signer, out var a) ? a.Record.AdminPublicKey.ToByteArray()
            : index.Carriers(signer).FirstOrDefault()?.IdentityPublicKey.ToByteArray();
        return point is not null && IdentityPublicKey.TryParse(point, out var key) ? key : null;
    }

    private void AddDecoded(bool primaryNode, SignedRecord s)
    {
        switch (s.Type)
        {
            case RecordType.Scope:
                ScopeRecords.Add((ScopeRecord.Parser.ParseFrom(s.Record), s));
                break;
            case RecordType.Admin:
                var a = AdminRecord.Parser.ParseFrom(s.Record);
                Admins.TryAdd(Hex(a.KeyId), (a, s));
                index.AddAdmin(a);
                break;
            case RecordType.Node:
                var n = NodeRecord.Parser.ParseFrom(s.Record);
                if (primaryNode)
                {
                    Nodes[n.NodeId] = (n, s);
                }
                else
                {
                    ConflictNodes.Add((n, s));
                }

                index.AddNode(n, s);
                break;
            case RecordType.EpochKey:
                EpochRecords.Add((EpochKeyRecord.Parser.ParseFrom(s.Record), s));
                break;
            case RecordType.Revocation:
                RevocationRecords.Add((RevocationRecord.Parser.ParseFrom(s.Record), s));
                index.AddRevocation(s);
                break;
            case RecordType.SchedulerClaim:
                index.AddClaim(s); // evaluated from the verified records only
                break;
        }
    }

    private HashSet<string> ByRoot() => RevocationRecords
        .Where(r => Hex(r.Signed.Signature.KeyId) == rootKeyId && index.FieldsMatch(r.Record))
        .Select(r => Hex(r.Record.KeyId))
        .ToHashSet(StringComparer.Ordinal);
}
