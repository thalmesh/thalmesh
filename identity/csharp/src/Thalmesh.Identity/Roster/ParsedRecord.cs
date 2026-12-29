using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>One input record after decoding (rule R1).</summary>
internal sealed record ParsedRecord(int Index, SignedRecord Signed, KeyId Signer, IMessage Message, IdentityPublicKey? VerifiedUnder = null)
{
    /// <summary>
    /// True when the record is signed by <paramref name="key"/>: already proven when it came as a
    /// <see cref="VerifiedRecord"/> checked under that same key, else checked now.
    /// </summary>
    internal bool SignedBy(IdentityPublicKey key) =>
        (VerifiedUnder is { } v && v.SameKey(key)) || RosterRecords.VerifiedBy(Signed, key);
}
