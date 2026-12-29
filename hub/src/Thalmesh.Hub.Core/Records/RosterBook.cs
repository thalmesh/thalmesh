using Google.Protobuf;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The current ROSTER records in memory, key by key, with the decoded state kept up to date. Only the hub service
/// writes ROSTER, so after loading it once the book is the truth and no request scans the bucket.
/// </summary>
public sealed class RosterBook
{
    private readonly IRecordVerifier verifier;
    private readonly Dictionary<string, (ulong Revision, SignedRecord Record)> entries = new(StringComparer.Ordinal);
    private readonly HashSet<(RecordType, string, string)> identities = [];
    private RosterState? state;

    /// <summary>Creates an empty book anchored at the verifier's scope root.</summary>
    public RosterBook(IRecordVerifier verifier)
    {
        this.verifier = verifier;
    }

    /// <summary>The highest revision held.</summary>
    public ulong Revision { get; private set; }

    /// <summary>The decoded state, rebuilt only after a change.</summary>
    public RosterState State => (state ??= Build()).Freeze();

    /// <summary>The current records, oldest revision first.</summary>
    public IReadOnlyList<(string Key, ulong Revision, SignedRecord Record)> Entries =>
        entries.OrderBy(e => e.Value.Revision).Select(e => (e.Key, e.Value.Revision, e.Value.Record)).ToList();

    /// <summary>True when the same record (type, record bytes, signer) is stored, whatever its signature bytes.</summary>
    public bool Holds(SignedRecord record) => record.Signature is not null && identities.Contains(RecordOrder.Identity(record));

    /// <summary>The record stored under a key, or null.</summary>
    public SignedRecord? Get(string key) => entries.TryGetValue(key, out var e) ? e.Record : null;

    /// <summary>Sets a key's record at a revision.</summary>
    public void Set(string key, ulong revision, SignedRecord record)
    {
        var replaced = entries.TryGetValue(key, out var old) ? old.Record : null;
        entries[key] = (revision, record);
        if (replaced is not null)
        {
            identities.Remove(RecordOrder.Identity(replaced));
        }

        identities.Add(RecordOrder.Identity(record));
        Revision = Math.Max(Revision, revision);
        if (state is null || (replaced is not null && replaced.Type is not (RecordType.EpochKey or RecordType.SchedulerClaim)))
        {
            state = null; // built on first read
            return;
        }

        // The evaluated state is kept and updated per put (3.3), never rebuilt under the write lock: a copy of the
        // stored records with the new one added, then evaluated, so readers of the old state are not disturbed.
        var next = state.Clone();
        if (replaced is not null)
        {
            next.RemoveReplaced(replaced);
        }

        next.Add(key, record);
        state = next; // evaluated (frozen) on the next read
    }

    /// <summary>
    /// Checks a record on its own (and that its signer is known) and decides where it is stored, without storing it.
    /// Storage is monotone (contract 3.3): a record that passes is stored under its contract key if that is free, else
    /// under conflict.&lt;hash&gt;, and validity is decided at evaluation. Only a node's newer epoch key and a signer's
    /// higher claim replace what they make meaningless.
    /// </summary>
    public (VerifyResult Verdict, PutOutcome Outcome) Check(SignedRecord record)
    {
        var v = verifier.Verify(record, State);
        if (!v.Ok)
        {
            return (v, PutOutcome.Refused);
        }

        var current = Get(v.Key);
        if (current is not null && RecordOrder.Identity(current) == RecordOrder.Identity(record))
        {
            return (v, PutOutcome.Identical); // the same record, whatever its signature bytes
        }

        if (current is not null && record.Type == RecordType.SchedulerClaim && !ClaimRules.Replaces(record, current))
        {
            return (v, PutOutcome.Superseded);
        }

        var replaces = current is not null && record.Type == RecordType.SchedulerClaim;
        var bound = SignerBounds.Check(record, State, verifier.RootKeyId, replaces);
        if (bound is not null)
        {
            return (VerifyResult.No(bound), PutOutcome.Refused);
        }

        if (current is null || replaces)
        {
            return (v, PutOutcome.Stored);
        }

        if (record.Type == RecordType.EpochKey)
        {
            // epoch.<node>.<signer>: one record per node and identity key; the newest stays (order independent).
            return (v, EpochRank(record).CompareTo(EpochRank(current)) > 0 ? PutOutcome.Stored : PutOutcome.Superseded);
        }

        var key = ConflictKey(record);
        return (v with { Key = key }, Get(key) is null ? PutOutcome.Stored : PutOutcome.Identical);
    }

    /// <summary>conflict.&lt;hex sha256(u8(type) || record bytes || signer key_id)[0:16]&gt; (contract 3.3).</summary>
    public static string ConflictKey(SignedRecord record) =>
        "conflict." + Convert.ToHexStringLower(SignedEnvelope.Digest(record).AsSpan(0, 16));

    private static (long CreatedAt, string EpochKeyId) EpochRank(SignedRecord s)
    {
        var e = EpochKeyRecord.Parser.ParseFrom(s.Record);
        return (e.CreatedAtUnixMs, RosterState.Hex(e.EpochKeyId));
    }

    private RosterState Build()
    {
        var s = verifier.NewState();
        foreach (var e in Entries)
        {
            s.Add(e.Key, e.Record);
        }

        return s.Freeze();
    }
}
