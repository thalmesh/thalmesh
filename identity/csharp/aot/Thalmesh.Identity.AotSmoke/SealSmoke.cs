using System.Text.Json;
using Google.Protobuf;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Identity.Seal;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.AotSmoke;

/// <summary>Runs the seal vectors: byte-identical envelopes, refusals, and the results of opening.</summary>
internal static class SealSmoke
{
    internal static int Run(string dir, List<string> failures)
    {
        var file = Hex.Load(dir, "seal/seal.json");
        var rosterFile = Hex.Load(dir, "roster/roster.json");
        var root = new RootKey(rosterFile.GetProperty("scope").GetString()!, IdentityPublicKey.Parse(rosterFile.Bytes("root_public_key")));
        var now = rosterFile.GetProperty("now_unix_ms").GetInt64();
        var count = 0;
        foreach (var vector in file.GetProperty("seals").EnumerateArray())
        {
            if (!Seals(vector))
            {
                failures.Add("seal " + vector.GetProperty("name").GetString());
            }

            count++;
        }

        using var sender = IdentityPrivateKey.Generate();
        var epoch = EpochKeyPair.Generate(0);
        var refusalRecipient = new SealRecipient(epoch.Id, epoch.PublicKey());
        foreach (var vector in file.GetProperty("refusals").EnumerateArray())
        {
            if (!Refuses(vector, sender, refusalRecipient))
            {
                failures.Add("refusal " + vector.GetProperty("name").GetString());
            }

            count++;
        }

        foreach (var vector in file.GetProperty("opens").EnumerateArray())
        {
            if (!Opens(vector, root, now))
            {
                failures.Add("open " + vector.GetProperty("name").GetString());
            }

            count++;
        }

        return count;
    }

    private static bool Seals(JsonElement vector)
    {
        var body = vector.Bytes("body");
        var signer = new FixedSigner(IdentityPublicKey.Parse(vector.Bytes("signer_public_key")), vector.Bytes("body_signature"));
        var recipients = vector.GetProperty("recipients").EnumerateArray().Select(r =>
        {
            KeyId.TryParse(r.GetProperty("epoch_key_id").GetString()!, out var id);
            return new SealRecipient(id, r.Bytes("public_key"));
        }).ToList();
        var randoms = new SealRandoms(vector.Bytes("content_key"), vector.Bytes("nonce"), vector.ByteList("ephemeral"));
        var envelope = EnvelopeSealer.SealWith(new SealInput(body, recipients, signer), EnvelopeSealer.HeaderFor(body), randoms);
        return envelope.ToByteArray().AsSpan().SequenceEqual(vector.Bytes("envelope"))
            && EnvelopeHeader.Aad(envelope.Header).AsSpan().SequenceEqual(vector.Bytes("header_aad"));
    }

    private static bool Refuses(JsonElement vector, IdentityPrivateKey sender, SealRecipient recipient)
    {
        var want = vector.GetProperty("reason").GetString() == "sender" ? SealRefusal.Sender : SealRefusal.TooLarge;
        try
        {
            EnvelopeSealer.Seal(new SealInput(vector.Bytes("body"), [recipient], sender));
            return false;
        }
        catch (SealRefusedException e)
        {
            return e.Reason == want;
        }
    }

    private static bool Opens(JsonElement vector, RootKey root, long now)
    {
        var records = vector.ByteList("roster_records").Select(r => SignedRecord.Parser.ParseFrom(r)).ToList();
        var roster = RosterLoader.Load(root, records, now).Roster;
        var keys = new OneKey(EpochKeyPair.FromScalar(vector.Bytes("epoch_private_scalar"), 0));
        var envelope = Envelope.Parser.ParseFrom(vector.Bytes("envelope"));
        try
        {
            var opened = EnvelopeOpener.Open(envelope, keys, roster);
            return vector.GetProperty("ok").GetBoolean()
                && opened.SignerNode == vector.GetProperty("signer_node").GetString()
                && opened.BodyBytes.AsSpan().SequenceEqual(vector.Bytes("body"));
        }
        catch (ReceiverRuleException e)
        {
            return !vector.GetProperty("ok").GetBoolean() && e.Rule == vector.GetProperty("rule").GetInt32();
        }
    }
}
