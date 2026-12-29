using System.Security.Cryptography;
using Google.Protobuf;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The parts of a SignedRecord the signature covers, and the envelope rules of contract 3.3: no unknown fields in
/// the envelope (C# keeps them, the signature does not cover them), and storage keys that hash only what the signature
/// binds, never the signature value (ECDSA is malleable: (r, n-s) is a second valid signature of the same record).
/// </summary>
public static class SignedEnvelope
{
    private static readonly MessageParser<SignedRecord> Strict = SignedRecord.Parser.WithDiscardUnknownFields(true);

    /// <summary>True when the SignedRecord or its Signature carries fields this version does not know.</summary>
    public static bool HasUnknownFields(SignedRecord s) =>
        Strict.ParseFrom(s.ToByteArray()).CalculateSize() != s.CalculateSize();

    /// <summary>sha256(u8(type) || record bytes || signer key_id), over the bytes as received.</summary>
    public static byte[] Digest(SignedRecord s)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData([(byte)s.Type]);
        h.AppendData(s.Record.Span);
        h.AppendData((s.Signature?.KeyId ?? ByteString.Empty).Span);
        return h.GetHashAndReset();
    }
}
