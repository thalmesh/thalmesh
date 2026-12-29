using System.Text.Json;
using Google.Protobuf;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Seal;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

public class SealVectorTests
{
    private static readonly JsonElement File = VectorFile.Load("seal/seal.json");

    [Fact]
    public void SealGivesByteIdenticalEnvelopes()
    {
        foreach (var vector in File.Items("seals"))
        {
            var name = vector.Text("name");
            var body = vector.Bytes("body");
            var signer = new FixedSigner(IdentityPublicKey.Parse(vector.Bytes("signer_public_key")), vector.Bytes("body_signature"));
            Assert.True(signer.PublicKey.Verify(EnvelopeSealer.BodyContext, body, vector.Bytes("body_signature")), name);
            var recipients = vector.Items("recipients").Select(r =>
            {
                KeyId.TryParse(r.Text("epoch_key_id"), out var id);
                return new SealRecipient(id, r.Bytes("public_key"));
            }).ToList();
            var randoms = new SealRandoms(vector.Bytes("content_key"), vector.Bytes("nonce"), vector.ByteList("ephemeral").ToList());

            var envelope = EnvelopeSealer.SealWith(new SealInput(body, recipients, signer), EnvelopeSealer.HeaderFor(body), randoms);

            Assert.Equal(vector.GetProperty("size_bucket").GetInt32(), (int)envelope.Header.SizeBucket);
            Assert.Equal(vector.Bytes("header_aad"), EnvelopeHeader.Aad(envelope.Header));
            Assert.True(vector.Bytes("envelope").AsSpan().SequenceEqual(envelope.ToByteArray()), name);
        }
    }

    [Fact]
    public void SealRefusesWhatTheVectorsRefuse()
    {
        using var sender = IdentityPrivateKey.Generate();
        var epoch = EpochKeyPair.Generate(0);
        foreach (var vector in File.Items("refusals"))
        {
            var name = vector.Text("name");
            var input = new SealInput(vector.Bytes("body"), [new SealRecipient(epoch.Id, epoch.PublicKey())], sender);
            var error = Assert.Throws<SealRefusedException>(() => EnvelopeSealer.Seal(input));
            var want = vector.Text("reason") == "sender" ? SealRefusal.Sender : SealRefusal.TooLarge;
            Assert.True(want == error.Reason, $"{name}: {error.Reason}");
        }
    }

    [Fact]
    public void OpenGivesTheBodyOrTheRule()
    {
        var rosterFile = VectorFile.Load("roster/roster.json");
        var root = new Roster.RootKey(rosterFile.Text("scope"), IdentityPublicKey.Parse(rosterFile.Bytes("root_public_key")));
        var now = rosterFile.GetProperty("now_unix_ms").GetInt64();
        foreach (var vector in File.Items("opens"))
        {
            var name = vector.Text("name");
            var roster = Roster.RosterLoader.Load(root, RosterVectorTests.Parse(vector.ByteList("roster_records")), now).Roster;
            var keys = new OneKey(EpochKeyPair.FromScalar(vector.Bytes("epoch_private_scalar"), 0));
            var envelope = Envelope.Parser.ParseFrom(vector.Bytes("envelope"));
            if (vector.Flag("ok"))
            {
                var opened = EnvelopeOpener.Open(envelope, keys, roster);
                Assert.Equal(vector.Text("signer_node"), opened.SignerNode);
                Assert.Equal(vector.Bytes("body"), opened.BodyBytes);
                continue;
            }

            var error = Assert.Throws<ReceiverRuleException>(() => EnvelopeOpener.Open(envelope, keys, roster));
            Assert.True(vector.GetProperty("rule").GetInt32() == error.Rule, $"{name}: rule {error.Rule}");
        }
    }
}
