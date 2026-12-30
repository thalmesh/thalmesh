using Google.Protobuf;
using Thalmesh.Agent.Identity;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Fakes;

/// <summary>
/// A stand-in for step 3's seal and open: no encryption. The SignedBody travels as the "ciphertext", the one
/// RecipientWrap names the recipient's epoch key id, and the signature key id is the sender's node id. Open accepts
/// an envelope only when a wrap names one of OwnKeys and checks the rules it can (schema, suite, signer = Body.node,
/// header = body). Enough to test the agent's logic around the crypto, nothing about the crypto itself.
/// </summary>
internal sealed class PlainCrypto(string self) : IEnvelopeCrypto
{
    public List<SealInput> Sealed { get; } = [];

    public HashSet<string> OwnKeys { get; } = [];

    public int MaxBody { get; set; } = 64 * 1024;

    /// <summary>When set, Open reports this signer whatever signed, to test the agent's own rule 5 check.</summary>
    public string? ReportSigner { get; set; }

    public Envelope Seal(SealInput input)
    {
        if (input.Body.Length > MaxBody)
        {
            throw new SealTooLargeException("too large");
        }

        Sealed.Add(input);
        var signed = new SignedBody
        {
            Body = ByteString.CopyFrom(input.Body),
            Signature = new Signature { Algorithm = SignatureAlgorithm.EcdsaP256Sha256, KeyId = ByteString.CopyFromUtf8(self) },
        };
        var header = input.Header.Clone();
        header.SizeBucket = SizeBucket._1K;
        var payload = new SealedPayload { Suite = Suite.HpkeP256Sha256Aes256Gcm, Ciphertext = signed.ToByteString() };
        foreach (var key in input.Recipients)
        {
            payload.Recipients.Add(new RecipientWrap { EpochKeyId = ByteString.CopyFrom(key.KeyId) });
        }

        return new Envelope { Header = header, Payload = payload };
    }

    public OpenResult Open(Envelope envelope, string scope)
    {
        if (envelope.Header?.SchemaMajor != 1)
        {
            return OpenResult.Rejected("schema");
        }

        if (envelope.Payload?.Suite != Suite.HpkeP256Sha256Aes256Gcm)
        {
            return OpenResult.Rejected("suite");
        }

        if (!envelope.Payload.Recipients.Any(r => OwnKeys.Contains(Convert.ToHexStringLower(r.EpochKeyId.Span))))
        {
            return OpenResult.Rejected("no own epoch key");
        }

        var signed = SignedBody.Parser.ParseFrom(envelope.Payload.Ciphertext);
        var body = Body.Parser.ParseFrom(signed.Body);
        var signer = signed.Signature.KeyId.ToStringUtf8();
        if (signer != body.Node)
        {
            return OpenResult.Rejected("signer is not body.node");
        }

        if (body.EnvelopeId != envelope.Header.EnvelopeId || body.Scope != envelope.Header.Scope || body.Once != envelope.Header.Once)
        {
            return OpenResult.Rejected("header does not match body");
        }

        return new OpenResult(body, ReportSigner ?? signer, FakeRoster.IdentityKeyOf(scope, signer), string.Empty);
    }
}
