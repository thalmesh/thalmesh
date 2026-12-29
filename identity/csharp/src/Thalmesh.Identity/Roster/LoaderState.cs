using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Wire;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>Load's state through its passes; the passes live in the other files of this partial class.</summary>
internal sealed partial class LoaderState
{
    private readonly RootKey root;
    private readonly long nowMs;
    private readonly Dictionary<RecordType, List<ParsedRecord>> byType = [];
    private Dictionary<KeyId, List<ParsedRecord>>? nodesByKey;

    // The admins V4 matches node records against (set with the A2 exemption).
    private Dictionary<KeyId, AdminKey> fieldAdmins = [];

    internal LoaderState(RootKey root, long nowMs)
    {
        this.root = root;
        this.nowMs = nowMs;
        Roster = new ScopeRoster(root);
    }

    internal ScopeRoster Roster { get; }

    internal List<Rejected> Rejected { get; } = [];

    private IReadOnlyList<ParsedRecord> Of(RecordType type) => byType.TryGetValue(type, out var list) ? list : [];

    private void Reject(ParsedRecord p, string rule, string reason)
    {
        Rejected.Add(new Rejected(p.Index, p.Signed.Type, rule, reason));
    }

    /// <summary>Rule R1: a known type, a known signature algorithm with a 16-byte key id, a record that parses, and the anchor's scope.</summary>
    internal void Decode(int index, SignedRecord signed, IdentityPublicKey? verifiedUnder = null)
    {
        var signerOk = RosterRecords.TrySignerId(signed, out var signer);
        var message = RosterLoader.NewRecord(signed.Type);
        var p = new ParsedRecord(index, signed, signer, message!, verifiedUnder);
        if (message is null)
        {
            Reject(p, "R1", $"unknown record type {(int)signed.Type}");
        }
        else if (!signerOk)
        {
            Reject(p, "R1", "unknown signature algorithm or bad key id");
        }
        else if (!TryParse(signed, message))
        {
            Reject(p, "R1", "record does not parse");
        }
        else if (RosterLoader.RecordScope(message) != root.Scope)
        {
            Reject(p, "R1", $"scope \"{RosterLoader.RecordScope(message)}\" is not \"{root.Scope}\"");
        }
        else
        {
            if (!byType.TryGetValue(signed.Type, out var list))
            {
                byType[signed.Type] = list = [];
            }

            list.Add(p);
        }
    }

    private static bool TryParse(SignedRecord signed, IMessage message)
    {
        return StrictUtf8.TryMerge(message, signed.Record, RosterLoader.SchemaOf(signed.Type));
    }
}
