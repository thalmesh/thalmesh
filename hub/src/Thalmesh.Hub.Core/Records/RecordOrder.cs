using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>The deterministic choices between stored records, the same on every hub (identity SPEC 2.1).</summary>
public static class RecordOrder
{
    /// <summary>The identity of a stored record: type, record bytes and signer key id; never the signature value.</summary>
    public static (RecordType Type, string Record, string Signer) Identity(SignedRecord s) =>
        (s.Type, Convert.ToHexStringLower(s.Record.Span), RosterState.Hex(s.Signature.KeyId));
}
