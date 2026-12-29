using Google.Protobuf;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Seal;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

/// <summary>Bad input to Seal and HeaderFor is an ArgumentException (a subclass for the refusals), never InvalidOperationException.</summary>
public class SealInputTests
{
    private readonly IdentityPrivateKey sender = IdentityPrivateKey.Generate();
    private readonly EpochKeyPair epoch = EpochKeyPair.Generate(1);

    [Fact]
    public void RefusalsAreArgumentExceptionsWithTheirReason()
    {
        var error = Assert.ThrowsAny<ArgumentException>(() => EnvelopeSealer.HeaderFor([0xff, 0xff, 0xff]));
        Assert.Equal(SealRefusal.Sender, Assert.IsType<SealRefusedException>(error).Reason);
        Assert.IsNotAssignableFrom<InvalidOperationException>(error);

        var empty = BodyBytes(b => b.SentAtUnixMs = -5);
        Assert.IsType<SealRefusedException>(Assert.ThrowsAny<ArgumentException>(() => EnvelopeSealer.HeaderFor(empty)));
        var local = BodyBytes(b => b.Scope = "local");
        Assert.IsType<SealRefusedException>(Assert.ThrowsAny<ArgumentException>(() => EnvelopeSealer.Seal(Input(local, Recipient()))));
        var big = BodyBytes(b => b.Payload = ByteString.CopyFrom(new byte[70_000]));
        var tooLarge = Assert.Throws<SealRefusedException>(() => EnvelopeSealer.Seal(Input(big, Recipient())));
        Assert.Equal(SealRefusal.TooLarge, tooLarge.Reason);
    }

    [Fact]
    public void ARecipientWhoseEpochKeyIdIsNotItsKeysIsRefused()
    {
        var body = BodyBytes(_ => { });
        var other = EpochKeyPair.Generate(1);
        var wrongId = new SealRecipient(other.Id, epoch.PublicKey());
        Assert.Throws<ArgumentException>(() => EnvelopeSealer.Seal(Input(body, wrongId)));
        Assert.Throws<ArgumentException>(() => EnvelopeSealer.Seal(Input(body, Recipient(), wrongId)));
    }

    [Fact]
    public void BadRecipientsSignersAndNullsAreArgumentExceptions()
    {
        var body = BodyBytes(_ => { });
        Assert.Throws<ArgumentException>(() => EnvelopeSealer.Seal(new SealInput(body, [], sender)));
        var offCurve = epoch.PublicKey();
        offCurve[64] ^= 1;
        Assert.Throws<ArgumentException>(() => EnvelopeSealer.Seal(Input(body, new SealRecipient(KeyId.ForEpochKey(offCurve), offCurve))));
        Assert.Throws<ArgumentException>(() => EnvelopeSealer.Seal(new SealInput(body, [Recipient()], new FixedSigner(sender.PublicKey, new byte[63]))));
        Assert.Throws<ArgumentException>(() => EnvelopeSealer.Seal(new SealInput(body, [Recipient()], new FixedSigner(sender.PublicKey, new byte[64]))));
        Assert.Throws<ArgumentNullException>(() => EnvelopeSealer.Seal(null!));
        Assert.Throws<ArgumentNullException>(() => EnvelopeSealer.HeaderFor(null!));
        Assert.Throws<ArgumentNullException>(() => EnvelopeSealer.Seal(new SealInput(null!, [Recipient()], sender)));
    }

    [Fact]
    public void AGoodInputStillSeals()
    {
        var envelope = EnvelopeSealer.Seal(Input(BodyBytes(_ => { }), Recipient()));
        Assert.Single(envelope.Payload.Recipients);
    }

    private SealRecipient Recipient() => new(epoch.Id, epoch.PublicKey());

    private SealInput Input(byte[] body, params SealRecipient[] recipients) => new(body, recipients, sender);

    private static byte[] BodyBytes(Action<Body> change)
    {
        var body = new Body
        {
            EnvelopeId = ByteString.CopyFrom(new byte[16]),
            Scope = "scope-a",
            Node = "node-a",
            SentAtUnixMs = 1_000_000,
            ExpiresAtUnixMs = 1_000_001,
        };
        change(body);
        return body.ToByteArray();
    }
}
