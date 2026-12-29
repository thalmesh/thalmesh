using System.Text.Json;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

public class SasVectorTests
{
    private static readonly JsonElement File = VectorFile.Load("sas/sas.json");

    [Fact]
    public void PairingsGiveTheirCommitmentAndSas()
    {
        foreach (var vector in File.Items("pairings"))
        {
            var request = vector.Bytes("request");
            var challenge = JoinChallenge.Parser.ParseFrom(vector.Bytes("challenge"));
            Assert.Equal(vector.Bytes("commitment"), PairingCode.Commitment(request));
            Assert.Equal(vector.Bytes("approver_nonce"), challenge.ApproverNonce.ToByteArray());
            Assert.Equal(vector.Bytes("root_key_id"), challenge.RootKeyId.ToByteArray());
            Assert.Equal(vector.Bytes("admin_key_id"), challenge.AdminKeyId.ToByteArray());
            Assert.Equal(vector.Text("sas"), PairingCode.Sas(request, challenge));

            var join = DeviceJoin.For(JoinRequest.Parser.ParseFrom(request));
            Assert.Equal(request, join.Raw);
            Assert.Equal(vector.Bytes("commitment"), join.Commitment);
            Assert.Equal(vector.Text("sas"), join.Reveal(challenge).Sas);
        }
    }

    [Fact]
    public void ApproverRefusesARequestThatDoesNotOpenTheCommitment()
    {
        var first = File.Items("pairings").First();
        KeyId.TryFromBytes(first.Bytes("root_key_id"), out var root);
        KeyId.TryFromBytes(first.Bytes("admin_key_id"), out var admin);
        foreach (var vector in File.Items("reveals"))
        {
            var approval = Approval.Begin(vector.Bytes("commitment"), root, admin);
            var request = vector.Bytes("request");
            Assert.True(PairingCode.Commitment(request).SequenceEqual(vector.Bytes("commitment")) == vector.Flag("valid"), vector.Text("name"));
            if (vector.Flag("valid"))
            {
                var (_, sas) = approval.Finish(request);
                Assert.Equal(PairingCode.Sas(request, approval.Challenge), sas);
            }
            else
            {
                Assert.Throws<PairingException>(() => approval.Finish(request));
            }
        }
    }

    [Fact]
    public void DeviceAnswersOneChallengePerRequest()
    {
        foreach (var vector in File.Items("second_challenges"))
        {
            var join = DeviceJoin.For(JoinRequest.Parser.ParseFrom(vector.Bytes("request")));
            var first = JoinChallenge.Parser.ParseFrom(vector.Bytes("first"));
            var second = JoinChallenge.Parser.ParseFrom(vector.Bytes("second"));
            join.Reveal(first);
            Assert.Throws<PairingException>(() => join.Reveal(second));
            join.Reveal(first);
            Assert.Equal(first, join.Challenge);
        }
    }

    [Fact]
    public void BundlesAreAcceptedOrRefusedAsTheVectorsSay()
    {
        foreach (var vector in File.Items("bundles"))
        {
            var name = vector.Text("name");
            var join = DeviceJoin.For(JoinRequest.Parser.ParseFrom(vector.Bytes("request")));
            join.Reveal(JoinChallenge.Parser.ParseFrom(vector.Bytes("challenge")));
            var bundle = SignedJoinBundle.Parser.ParseFrom(vector.Bytes("bundle"));
            var now = vector.GetProperty("now_unix_ms").GetInt64();
            if (!vector.Flag("valid"))
            {
                Assert.True(Throws(() => join.Complete(bundle, now)), name);
                continue;
            }

            var joined = join.Complete(bundle, now);
            var want = vector.Items("hubs").Select(h => (h.Text("node_id"), string.Join("|", h.GetProperty("hub_leaf_urls").EnumerateArray().Select(u => u.GetString()))));
            Assert.Equal(want, joined.Hubs.Select(h => (h.Record.NodeId, string.Join("|", h.Record.HubLeafUrls))));
        }
    }

    [Fact]
    public void BundleBeforeRevealIsRefused()
    {
        var vector = File.Items("bundles").First();
        var join = DeviceJoin.For(JoinRequest.Parser.ParseFrom(vector.Bytes("request")));
        var bundle = SignedJoinBundle.Parser.ParseFrom(vector.Bytes("bundle"));
        Assert.Throws<PairingException>(() => join.Complete(bundle, vector.GetProperty("now_unix_ms").GetInt64()));
    }

    [Fact]
    public void ApproverChecksGiveTheirVerdicts()
    {
        var checks = File.GetProperty("approver_checks");
        var roster = RosterLoader.Load(RosterVectorTests.Root(), RosterVectorTests.Parse(checks.ByteList("roster_records")), RosterVectorTests.Now()).Roster;
        foreach (var vector in checks.Items("cases"))
        {
            var request = JoinRequest.Parser.ParseFrom(vector.Bytes("request"));
            var want = vector.Text("verdict");
            var got = "ok";
            try
            {
                ApproverRecords.CheckRequest(roster, request, vector.Flag("re_enrol"));
            }
            catch (PairingException e)
            {
                got = Verdict(e.Refusal);
            }

            Assert.True(want == got, $"{vector.Text("name")}: {got}");
        }
    }

    private static string Verdict(RequestRefusal? refusal) => refusal switch
    {
        RequestRefusal.OtherScope => "other_scope",
        RequestRefusal.NodeExists => "node_exists",
        RequestRefusal.ClaimTaken => "claim_taken",
        RequestRefusal.SameKey => "same_key",
        _ => "error",
    };

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (PairingException)
        {
            return true;
        }
    }
}
