using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>What the hub stores of scheduler claims (contract 3.3). Their evaluation is the shared vectors' part.</summary>
public sealed class ClaimStorageTests
{
    private const string Nk1 = "UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN";

    [Fact]
    public void OneClaimPerHostSignerAndRoleStaysTheHighestInAnyOrder()
    {
        var (t, b) = Setup();
        var second = Claim(t.Admin, "node-a", "other-scheduler", 2);
        Assert.Equal(PutOutcome.Stored, Put(b, second));
        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin, "node-a", "dispatcher", 1))); // another role: a slot of its own
        Assert.Equal(PutOutcome.Superseded, Put(b, Claim(t.Admin, "node-a", "other-scheduler", 1))); // an older one arriving late
        Assert.Equal(PutOutcome.Identical, Put(b, second));
        Assert.Equal(PutOutcome.Identical, Put(b, Claim(t.Admin, "node-a", "other-scheduler", 2))); // the same, signed again

        Assert.Equal(2, b.Entries.Count(e => e.Key.StartsWith("claim.node-a.", StringComparison.Ordinal)));
        Assert.True(b.State.Roster.TryGetClaim("node-a", out var claim));
        Assert.Equal(("other-scheduler", 2UL, false), (claim.SchedulerRole, claim.Epoch, claim.Conflict));

        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin, "node-a", "dispatcher", 2))); // replaces epoch 1 and conflicts
        Assert.Equal(2, b.Entries.Count(e => e.Record.Type == RecordType.SchedulerClaim));
        Assert.True(b.State.Roster.TryGetClaim("node-a", out claim));
        Assert.True(claim.Conflict);

        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin, "node-a", "", 3))); // released: the slot of "no scheduler"
        Assert.Equal(3, b.Entries.Count(e => e.Record.Type == RecordType.SchedulerClaim));
        Assert.True(b.State.Roster.TryGetClaim("node-a", out claim));
        Assert.Equal((string.Empty, 3UL, false), (claim.SchedulerRole, claim.Epoch, claim.Conflict));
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
        var (v, o) = b.Check(Claim(t.Admin, host, role, epoch));
        Assert.Equal((PutOutcome.Refused, "scope, host node id, scheduler role or epoch is not valid"), (o, v.Reason));
    }

    [Fact]
    public void AClaimThatEvaluationRefusesReplacesNothing()
    {
        var (t, b) = Setup();
        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin, "node-a", "dispatcher", 1)));
        var genuine = Claim(t.Admin, "node-a", "dispatcher", 2);
        var tampered = genuine.Clone();
        tampered.Signature.Algorithm = SignatureAlgorithm.Unspecified;
        Assert.Equal(PutOutcome.Refused, Put(b, tampered));

        // The last role counts for the protobuf parser, but the first is not UTF-8.
        var notUtf8 = t.Admin.Sign(RecordType.SchedulerClaim, [0x1a, 0x01, 0xff, .. genuine.Record.ToByteArray()]);
        Assert.Equal((PutOutcome.Refused, "record does not decode"), (b.Check(notUtf8).Outcome, b.Check(notUtf8).Verdict.Reason));
        Assert.Equal(PutOutcome.Stored, Put(b, genuine));
    }

    [Fact]
    public void TheCapCountsSlotsNotChangesAndARootRevocationEndsThem()
    {
        var (t, b) = Setup();
        Put(b, t.AdminRecord(admin: t.Admin2));
        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin, "node-a", "dispatcher", 1)));
        for (var i = 1; i < SignerBounds.Cap; i++)
        {
            var claim = Claim(t.Admin, $"n-{i}", "dispatcher", 1);
            b.Set($"claim.n-{i}.{t.Admin.KeyIdHex}.dispatcher", b.Revision + 1, claim); // stored as a put would
        }

        var (v, o) = b.Check(Claim(t.Admin, "n-over", "dispatcher", 1));
        Assert.Equal((PutOutcome.Refused, SignerBounds.CapReason), (o, v.Reason));
        for (ulong epoch = 2; epoch < 5; epoch++)
        {
            Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin, "node-a", "dispatcher", epoch))); // a change takes no new place
        }

        Assert.Equal(SignerBounds.Cap, b.State.StoredBy(t.Admin.KeyIdHex).Claims);
        Assert.Equal(PutOutcome.Stored, Put(b, Claim(t.Admin2, "node-a", "dispatcher", 6))); // each signer has its own cap

        Put(b, t.KeyRevocation(t.Admin2));
        (v, o) = b.Check(Claim(t.Admin2, "node-a", "dispatcher", 7));
        Assert.Equal((PutOutcome.Refused, "signer key is revoked by the root"), (o, v.Reason));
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
