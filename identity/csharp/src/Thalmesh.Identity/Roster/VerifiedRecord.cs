using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>
/// A roster record whose signature this library has checked under a named public key. Only
/// <see cref="TryVerify"/> creates one, so holding it proves the check: a store that keeps the records it
/// verified at put time can hand them to <see cref="RosterLoader.Load(RootKey, IEnumerable{VerifiedRecord}, long)"/>,
/// which then skips the signature check wherever a rule expects exactly that key. Every other rule still runs.
/// The record is a private copy taken before the check, so changing the caller's record (or a copy handed out
/// by <see cref="Record"/>) afterwards cannot change what was verified.
/// </summary>
public sealed class VerifiedRecord
{
    private readonly SignedRecord inner;

    private VerifiedRecord(SignedRecord inner, IdentityPublicKey signer)
    {
        this.inner = inner;
        Signer = signer;
    }

    /// <summary>A fresh copy of the verified record (changing it changes nothing here).</summary>
    public SignedRecord Record => DeepCopy(inner);

    /// <summary>The public key the signature was checked under (its key id is the record's signer key id).</summary>
    public IdentityPublicKey Signer { get; }

    /// <summary>The private copy, for the loader only.</summary>
    internal SignedRecord Inner => inner;

    /// <summary>
    /// Checks that <paramref name="record"/> names <paramref name="signer"/>'s key id and that its signature
    /// verifies under that key (context thalmesh.v1.RosterRecord over u8(type) || record). The check runs on a
    /// private copy of the record's bytes, and only that copy is kept.
    /// </summary>
    public static bool TryVerify(SignedRecord record, IdentityPublicKey signer, out VerifiedRecord verified)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(signer);
        verified = null!;
        var copy = DeepCopy(record);
        if (!RosterRecords.VerifiedBy(copy, signer))
        {
            return false;
        }

        verified = new VerifiedRecord(copy, signer);
        return true;
    }

    // A copy that shares no buffer with the original (Clone shares ByteStrings, which may wrap a caller's buffer).
    private static SignedRecord DeepCopy(SignedRecord record) => SignedRecord.Parser.ParseFrom(record.ToByteArray());
}
