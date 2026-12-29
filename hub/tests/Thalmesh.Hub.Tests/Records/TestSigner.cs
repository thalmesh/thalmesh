using System.Security.Cryptography;
using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>A throwaway P-256 signing key (scope root, admin or identity key), created per test run.</summary>
internal sealed class TestSigner
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public TestSigner()
    {
        var p = key.ExportParameters(false);
        Point = [0x04, .. p.Q.X!, .. p.Q.Y!];
        KeyId = P256.KeyId(Point);
    }

    public byte[] Point { get; }

    public byte[] KeyId { get; }

    public string KeyIdHex => Convert.ToHexStringLower(KeyId);

    /// <summary>Signs a record message under the contract's record signature input.</summary>
    public SignedRecord Sign(RecordType type, IMessage record) => Sign(type, record.ToByteArray());

    /// <summary>Signs these exact record bytes.</summary>
    public SignedRecord Sign(RecordType type, byte[] bytes)
    {
        var sig = key.SignData(P256.RecordSignatureInput((int)type, bytes), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new SignedRecord
        {
            Type = type,
            Record = ByteString.CopyFrom(bytes),
            Signature = new Signature
            {
                Algorithm = SignatureAlgorithm.EcdsaP256Sha256,
                KeyId = ByteString.CopyFrom(KeyId),
                Value = ByteString.CopyFrom(sig),
            },
        };
    }
}
