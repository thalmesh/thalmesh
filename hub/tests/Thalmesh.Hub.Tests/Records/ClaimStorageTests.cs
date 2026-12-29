using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>What the hub stores of scheduler claims (contract 3.3). Their evaluation is the shared vectors' part.</summary>
public sealed class ClaimStorageTests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";

    [Fact]
    public void EveryDistinctClaimStaysAndTheHighestEpochCounts()
    {
        var (t, b) = Setup();
        var second = Claim(t.Admin, "node-a", "other-scheduler", 2);
        Assert.Equal(PutOutcome.Stored, Put(b, second));
        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin, "node-a", "dispatcher", 1))); // an older one arriving late
        Assert.Equal(PutOutcome.Identical, Put(b, second));
        Assert.Equal(PutOutcome.Identical, Put(b, Claim(t.Admin, "node-a", "other-scheduler", 2))); // the same, signed again

        Assert.Equal(2, b.Entries.Count(e => e.Key.StartsWith("claim.node-a.", StringComparison.Ordinal)));
        Assert.True(b.State.Roster.TryGetClaim("node-a", out var claim));
        Assert.Equal(("other-scheduler", 2UL, false), (claim.SchedulerRole, claim.Epoch, claim.Conflict));
    }

    [Fact]
    public void AClaimForANodeThatIsNotEnrolledYetIsStoredAndCountsLater()
    {
        var (t, b) = Setup();
        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin, "node-b", "dispatcher", 1)));
        Assert.False(b.State.Roster.TryGetClaim("node-b", out _));

        Put(b, t.NodeRecord("node-b", "n6sia6tfe732nvp7jrq5", "UDL3NKV42MANT45DFSWWEJJRLXE35NGSJHIVQJB2Q2KGLHX3ADG75IAJ"));
        Assert.True(b.State.Roster.TryGetClaim("node-b", out _));
    }

    [Fact]
    public void OnlyAnAdminKeyMakesTheHubStoreAClaim()
    {
        var (t, b) = Setup();
        Assert.Equal(PutOutcome.Refused, Put(b, Claim(t.Root, "node-a", "dispatcher", 1)));
        Assert.Equal(PutOutcome.Refused, Put(b, Claim(t.Identities["node-a"], "node-a", "dispatcher", 1)));
        Assert.Equal(PutOutcome.Refused, Put(b, Claim(t.Admin2, "node-a", "dispatcher", 1))); // not named by a record yet

        var forged = Claim(t.Admin2, "node-a", "dispatcher", 1);
        forged.Signature.KeyId = Claim(t.Admin, "node-a", "dispatcher", 1).Signature.KeyId;
        Assert.Equal((PutOutcome.Refused, Refusals.BadSignature), (b.Check(forged).Outcome, b.Check(forged).Verdict.Reason));
        Assert.DoesNotContain(b.Entries, e => e.Record.Type == RecordType.SchedulerClaim);
    }

    [Theory]
    [InlineData("Not A Node", "dispatcher", 1UL)]
    [InlineData("node-a", "Not A Role", 1UL)]
    [InlineData("node-a", "dispatcher", 0UL)]
    public void ABadShapeIsRefused(string host, string role, ulong epoch)
    {
        var (t, b) = Setup();
        Assert.Equal(PutOutcome.Refused, Put(b, Claim(t.Admin, host, role, epoch)));
    }

    [Fact]
    public void AnAdminKeyStoresAtMostTheCapOfClaimsAndNothingAfterARootRevocation()
    {
        var (t, b) = Setup();
        Put(b, t.AdminRecord(admin: t.Admin2));
        for (var epoch = 1; epoch <= SignerBounds.Cap; epoch++)
        {
            b.Set($"claim.node-a.{epoch}", b.Revision + 1, Claim(t.Admin, "node-a", "dispatcher", (ulong)epoch)); // stored as a put would
        }

        var (v, o) = b.Check(Claim(t.Admin, "node-a", "dispatcher", SignerBounds.Cap + 1));
        Assert.Equal((PutOutcome.Refused, SignerBounds.CapReason), (o, v.Reason));
        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin2, "node-a", "dispatcher", SignerBounds.Cap + 1))); // each signer has its own

        Put(b, t.KeyRevocation(t.Admin2));
        Assert.Equal(PutOutcome.Refused, Put(b, Claim(t.Admin2, "node-a", "dispatcher", SignerBounds.Cap + 2)));
    }

    private static SignedRecord Claim(TestSigner signer, string host, string role, ulong epoch) =>
        signer.Sign(RecordType.SchedulerClaim, new SchedulerClaim { Scope = "scope-a", HostNodeId = host, SchedulerRole = role, Epoch = epoch, IssuedAtUnixMs = 1 });

    private static PutOutcome Put(RosterBook b, SignedRecord r)
    {
        var (v, o) = b.Check(r);
        if (v.Ok && o == PutOutcome.Stored)
        {
            b.Set(v.Key, b.Revision + 1, r);
        }

        return o;
    }

    private static (TestRoster T, RosterBook B) Setup()
    {
        var t = new TestRoster("scope-a");
        var b = new RosterBook(t.Verifier());
        Put(b, t.ScopeRecord("node-a"));
        Put(b, t.AdminRecord());
        Put(b, t.NodeRecord("node-a", "zan6augvpjvs42mxeb4c", Nk1, "hub"));
        return (t, b);
    }
}
