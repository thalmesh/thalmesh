using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>Signing and checking of roster records (SPEC.md section 1 and 2.1).</summary>
public static class RosterRecords
{
    /// <summary>The signature context of every roster record.</summary>
    public const string Context = "thalmesh.v1.RosterRecord";

    /// <summary>The signed bytes of a record without the context: u8(type) || record.</summary>
    public static byte[] SignatureInput(RecordType type, ReadOnlySpan<byte> record)
    {
        var input = new byte[1 + record.Length];
        input[0] = (byte)type;
        record.CopyTo(input.AsSpan(1));
        return input;
    }

    /// <summary>Serializes <paramref name="message"/> and signs it as a record of <paramref name="type"/>.</summary>
    public static SignedRecord Sign(IIdentitySigner signer, RecordType type, IMessage message)
    {
        if (type <= RecordType.Unspecified || (int)type > 255)
        {
            throw new ArgumentException("bad record type", nameof(type));
        }

        var raw = message.ToByteArray();
        var signature = SignatureForm.SignNormalized(signer, Context, SignatureInput(type, raw));
        return new SignedRecord
        {
            Type = type,
            Record = ByteString.CopyFrom(raw),
            Signature = new Signature
            {
                Algorithm = SignatureAlgorithm.EcdsaP256Sha256,
                KeyId = ByteString.CopyFrom(signer.PublicKey.KeyId.Span),
                Value = ByteString.CopyFrom(signature),
            },
        };
    }

    /// <summary>The record's signer key id, or false when the signature block is missing, of an unknown algorithm or malformed.</summary>
    internal static bool TrySignerId(SignedRecord record, out KeyId id)
    {
        var signature = record.Signature;
        if (signature is null || signature.Algorithm != SignatureAlgorithm.EcdsaP256Sha256)
        {
            id = default;
            return false;
        }

        return KeyId.TryFromBytes(signature.KeyId.Span, out id);
    }

    /// <summary>True when the record's signature names <paramref name="key"/>'s key id and verifies under it.</summary>
    internal static bool VerifiedBy(SignedRecord record, IdentityPublicKey key)
    {
        if (!TrySignerId(record, out var id) || id != key.KeyId)
        {
            return false;
        }

        return key.Verify(Context, SignatureInput(record.Type, record.Record.Span), record.Signature.Value.Span);
    }
}
