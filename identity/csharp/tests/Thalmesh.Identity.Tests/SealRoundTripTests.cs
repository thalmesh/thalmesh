using Google.Protobuf;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Identity.Seal;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

public class SealRoundTripTests
{
    [Theory]
    [InlineData(0, SizeBucket._1K)]
    [InlineData(900, SizeBucket._1K)]
    [InlineData(1000, SizeBucket._4K)]
    [InlineData(4050, SizeBucket._16K)]
    [InlineData(17000, SizeBucket._64K)]
    public void PaddingReachesTheBucketExactly(int payload, SizeBucket expected)
    {
        var signed = new SignedBody
        {
            Body = ByteString.CopyFrom(new byte[payload]),
            Signature = new Signature { KeyId = ByteString.CopyFrom(new byte[16]), Value = ByteString.CopyFrom(new byte[64]) },
        };
        var (padded, bucket) = BodyPadding.Pad(signed);
        Assert.Equal(expected, bucket);
        Assert.Equal(SizeBuckets.SizeOf(bucket), padded.Length);
        Assert.Equal(signed.Body, SignedBody.Parser.ParseFrom(padded).Body);
    }

    [Fact]
    public void PaddingIsExactAroundEveryBucketEdge()
    {
        foreach (var edge in new[] { 1024, 4096, 16384, 65536 })
        {
            for (var payload = edge - 110; payload <= edge - 70 && payload <= 65536 - 110; payload++)
            {
                var signed = new SignedBody
                {
                    Body = ByteString.CopyFrom(new byte[payload]),
                    Signature = new Signature { KeyId = ByteString.CopyFrom(new byte[16]), Value = ByteString.CopyFrom(new byte[64]) },
                };
                var (padded, bucket) = BodyPadding.Pad(signed);
                Assert.Equal(SizeBuckets.SizeOf(bucket), padded.Length);
            }
        }
    }

    [Fact]
    public void PaddingRefusesABodyAbove64K()
    {
        var signed = new SignedBody { Body = ByteString.CopyFrom(new byte[70_000]) };
        Assert.Equal(SealRefusal.TooLarge, Assert.Throws<SealRefusedException>(() => BodyPadding.Pad(signed)).Reason);
    }

    [Fact]
    public void SealedEnvelopeOpensAndATamperedOneDoesNot()
    {
        var (roster, sender, epochKey) = Setup();
        var body = BodyFor("node-a", 5_000);
        var envelope = EnvelopeSealer.Seal(new SealInput(body.ToByteArray(), [Recipient(epochKey)], sender));
        var opened = EnvelopeOpener.Open(envelope, new OneKey(epochKey), roster);
        Assert.Equal("node-a", opened.SignerNode);
        Assert.Equal(sender.PublicKey.KeyId, opened.SignerKeyId);
        Assert.Equal(body, opened.Body);
        Assert.Equal(1_020_000, envelope.Header.ExpiresAtUnixMs);

        envelope.Payload.Ciphertext = ByteString.CopyFrom(envelope.Payload.Ciphertext.ToByteArray().Select(b => (byte)(b ^ 1)).ToArray());
        Assert.Equal(3, Assert.Throws<ReceiverRuleException>(() => EnvelopeOpener.Open(envelope, new OneKey(epochKey), roster)).Rule);
    }

    [Fact]
    public void SealOpensWhenTheSignerReturnsHighS()
    {
        var (roster, sender, epochKey) = Setup();
        var signer = new HighSSigner(sender);
        var envelope = EnvelopeSealer.Seal(new SealInput(BodyFor("node-a", 10).ToByteArray(), [Recipient(epochKey)], signer));
        Assert.Equal("node-a", EnvelopeOpener.Open(envelope, new OneKey(epochKey), roster).SignerNode);
        var signed = SignedBody.Parser.ParseFrom(Open(envelope, epochKey));
        Assert.True(new System.Numerics.BigInteger(signed.Signature.Value.Span[32..], isUnsigned: true, isBigEndian: true) <= P256Order >> 1);
    }

    [Fact]
    public void SealRefusesASignerThatDoesNotGiveR1S()
    {
        var (_, sender, epochKey) = Setup();
        var body = BodyFor("node-a", 10).ToByteArray();
        Assert.Throws<ArgumentException>(() =>
            EnvelopeSealer.Seal(new SealInput(body, [Recipient(epochKey)], new FixedSigner(sender.PublicKey, new byte[72]))));
        Assert.Throws<ArgumentException>(() =>
            EnvelopeSealer.Seal(new SealInput(body, [Recipient(epochKey)], new FixedSigner(sender.PublicKey, new byte[64]))));
    }

    [Fact]
    public void SealChecksTheSenderRules()
    {
        var (_, sender, epochKey) = Setup();
        var good = BodyFor("node-a", 10);
        foreach (var bad in new[]
        {
            With(good, b => b.EnvelopeId = ByteString.CopyFrom(new byte[15])),
            With(good, b => b.Scope = "local"),
            With(good, b => b.SentAtUnixMs = 0),
            With(good, b => b.ExpiresAtUnixMs = b.SentAtUnixMs - 1),
            With(good, b => b.ExpiresAtUnixMs = b.SentAtUnixMs + EnvelopeSealer.MaxLifeMs + 1),
            With(good, b => b.ExpiresAtUnixMs = long.MaxValue),
        })
        {
            var error = Assert.Throws<SealRefusedException>(() => EnvelopeSealer.Seal(new SealInput(bad.ToByteArray(), [Recipient(epochKey)], sender)));
            Assert.Equal(SealRefusal.Sender, error.Reason);
        }

        var atLimit = With(good, b => b.ExpiresAtUnixMs = b.SentAtUnixMs + EnvelopeSealer.MaxLifeMs);
        Assert.Equal(1u, EnvelopeSealer.HeaderFor(atLimit.ToByteArray()).SchemaMajor);
    }

    [Fact]
    public void HeaderExpiryRoundsUpToTheMinuteAndRefusesOverflow()
    {
        Assert.Equal((0L, true), EnvelopeHeader.HeaderExpiry(0));
        Assert.Equal((60_000L, true), EnvelopeHeader.HeaderExpiry(1));
        Assert.Equal((60_000L, true), EnvelopeHeader.HeaderExpiry(60_000));
        Assert.False(EnvelopeHeader.HeaderExpiry(-1).Ok);
        Assert.False(EnvelopeHeader.HeaderExpiry(long.MaxValue).Ok);
        Assert.True(EnvelopeHeader.HeaderExpiry(long.MaxValue - 59_999).Ok);
        Assert.False(EnvelopeHeader.HeaderExpiry(long.MaxValue - 59_998).Ok);
    }

    [Fact]
    public void AadRefusesAnUnknownBucketThatWouldAliasAKnownOne()
    {
        var header = new RoutingHeader { SchemaMajor = 1, Scope = "scope-a", EnvelopeId = ByteString.CopyFrom(new byte[16]), SizeBucket = (SizeBucket)257 };
        Assert.Throws<ArgumentException>(() => EnvelopeHeader.Aad(header));
        header.SizeBucket = SizeBucket._4K;
        Assert.Equal(0x02, EnvelopeHeader.Aad(header)[^10]);
    }

    private static readonly System.Numerics.BigInteger P256Order = System.Numerics.BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);

    private static Body With(Body body, Action<Body> change)
    {
        var copy = body.Clone();
        change(copy);
        return copy;
    }

    private static Body BodyFor(string node, int payload) => new()
    {
        EnvelopeId = ByteString.CopyFrom(new byte[16]),
        Scope = Scope,
        Node = node,
        SentAtUnixMs = 1_000_000,
        ExpiresAtUnixMs = 1_000_001,
        Payload = ByteString.CopyFrom(new byte[payload]),
    };

    private static SealRecipient Recipient(EpochKeyPair key) => new(key.Id, key.PublicKey());

    private static byte[] Open(Envelope envelope, EpochKeyPair key)
    {
        var aad = EnvelopeHeader.Aad(envelope.Header);
        var wrap = envelope.Payload.Recipients[0];
        var contentKey = HpkeP256.Open(wrap.Enc.ToByteArray(), key.Scalar(), EnvelopeHeader.WrapInfo(Scope, key.Id.Span), aad, wrap.WrappedKey.ToByteArray());
        return AesGcmBox.Open(contentKey, envelope.Payload.Nonce.ToByteArray(), envelope.Payload.Ciphertext.ToByteArray(), aad);
    }

    private static (ScopeRoster Roster, IdentityPrivateKey Sender, EpochKeyPair Epoch) Setup()
    {
        var root = IdentityPrivateKey.Generate();
        var admin = IdentityPrivateKey.Generate();
        var sender = IdentityPrivateKey.Generate();
        var roster = RosterLoader.Load(new RootKey(Scope, root.PublicKey), [
            RosterRecords.Sign(root, RecordType.Scope, new ScopeRecord { Scope = Scope, RootPublicKey = ByteString.CopyFrom(root.PublicKey.ToBytes()), Version = 1 }),
            RosterRecords.Sign(root, RecordType.Admin, new AdminRecord { Scope = Scope, AdminPublicKey = ByteString.CopyFrom(admin.PublicKey.ToBytes()), KeyId = ByteString.CopyFrom(admin.PublicKey.KeyId.Span) }),
            ApproverRecords.NodeRecord(admin, Request("node-a", sender.PublicKey), new Grant([], [], [], 5)),
        ], 2000).Roster;
        return (roster, sender, EpochKeyPair.Generate(1000));
    }

    private const string Scope = "scope-a";

    private static JoinRequest Request(string nodeId, IdentityPublicKey key) => new()
    {
        Scope = Scope,
        NodeId = nodeId,
        Kind = DeviceKind.Node,
        IdentityPublicKey = ByteString.CopyFrom(key.ToBytes()),
        NatsUser = "U" + new string('A', 55),
        Mailbox = MailboxId.New(),
        DeviceNonce = ByteString.CopyFrom(new byte[16]),
    };
}
