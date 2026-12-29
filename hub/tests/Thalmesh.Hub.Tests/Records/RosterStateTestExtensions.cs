using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>Adds a record to a state under the key the contract gives it, for unit tests that skip the verifier.</summary>
internal static class RosterStateTestExtensions
{
    public static void Add(this RosterState s, SignedRecord r) => s.Add(Key(r), r);

    private static string Key(SignedRecord r) => r.Type switch
    {
        RecordType.Scope => "scope." + ScopeRecord.Parser.ParseFrom(r.Record).Version,
        RecordType.Admin => "admin." + RosterState.Hex(AdminRecord.Parser.ParseFrom(r.Record).KeyId),
        RecordType.Node => "node." + NodeRecord.Parser.ParseFrom(r.Record).NodeId,
        RecordType.EpochKey => "epoch." + EpochKeyRecord.Parser.ParseFrom(r.Record).NodeId,
        RecordType.Revocation => "revoked." + RosterState.Hex(RevocationRecord.Parser.ParseFrom(r.Record).KeyId),
        _ => "other",
    };
}
