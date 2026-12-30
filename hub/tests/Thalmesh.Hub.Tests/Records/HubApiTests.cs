using Google.Protobuf;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Tests.Abuse;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>The hub API on a real nats-server: the node through its leaf, the app over WebSocket.</summary>
public sealed class HubApiTests
{
    private static readonly string Scope = Nats.LoopbackScope.Scope;

    [Fact]
    public async Task ANodeStoresItsOwnEpochKeyAndEveryoneSeesIt()
    {
        await using var f = await ApiFixture.StartAsync();
        await using var watch = await f.App.SubscribeCoreAsync<byte[]>(HubApi.RosterWatch(Scope));
        await f.App.PingAsync();
        var mine = f.Records.EpochRecord("node-n", "node-n");
        var put = await ApiFixture.PutAsync(f.Node, HubApi.RosterPut(Scope), mine);
        Assert.True(put.Ok, put.Reason);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var seen = await watch.Msgs.ReadAsync(cts.Token);
        Assert.Equal(mine, SignedRecord.Parser.ParseFrom(seen.Data));

        var chunk = RosterChunk.Parser.ParseFrom((await f.Node.RequestAsync<byte[], byte[]>(
            HubApi.RosterGet(Scope), new RosterGet().ToByteArray())).Data);
        Assert.Contains(mine, chunk.Records);
        Assert.False(chunk.More);
        var after = RosterChunk.Parser.ParseFrom((await f.App.RequestAsync<byte[], byte[]>(
            HubApi.RosterGet(Scope), new RosterGet { AfterRevision = chunk.Revision }.ToByteArray())).Data);
        Assert.Empty(after.Records);
    }

    [Fact]
    public async Task AnotherNodesEpochKeyIsRefused()
    {
        await using var f = await ApiFixture.StartAsync();
        var forged = f.Records.EpochRecord("node-v", "node-n");
        var put = await ApiFixture.PutAsync(f.Node, HubApi.RosterPut(Scope), forged);
        Assert.False(put.Ok); // only node-v's own identity key signs node-v's epochs (3.3)
        Assert.Null((await f.Roster.StateAsync()).CurrentEpoch("node-v"));
    }

    public static TheoryData<string, string> NonInboxReplies()
    {
        var data = new TheoryData<string, string>();
        foreach (var subject in new[] { "roster.put", "roster.get", "lease.put", "lease.get" })
        {
            foreach (var target in new[] { "mailbox", "$KV.ROSTER.revoked.00112233445566778899aabbccddeeff", "_INBOX.not-a-node-prefix", "" })
            {
                data.Add(subject, target);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NonInboxReplies))]
    public async Task TheHubAnswersOnlyToInboxSubjects(string api, string target)
    {
        await using var f = await ApiFixture.StartAsync();
        var subject = $"{Scope}.hub.{api}";
        var reply = target == "mailbox" ? MailNames.MailboxSubject(Scope, f.Scope.Mailboxes["node-v"]) : target;
        var mailBefore = (await new NatsJSContext(f.Scope.Service).GetStreamAsync(MailNames.Stream)).Info.State.Messages;
        var rosterBefore = (await f.Roster.EntriesAsync()).Count;
        var payload = api == "roster.put" ? f.Records.EpochRecord("node-n", "node-n").ToByteArray() : new RosterGet().ToByteArray();
        await f.App.PublishAsync(subject, payload, replyTo: reply.Length == 0 ? null : reply);
        await f.App.PingAsync();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (f.Server.Dropped == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Equal(1, f.Server.Dropped);
        Assert.Equal(mailBefore, (await new NatsJSContext(f.Scope.Service).GetStreamAsync(MailNames.Stream)).Info.State.Messages);
        Assert.Equal(rosterBefore, (await f.Roster.EntriesAsync()).Count);
    }

    [Fact]
    public async Task MalformedAndOversizedRequestsAreRefusedAndTheLoopKeepsAnswering()
    {
        await using var f = await ApiFixture.StartAsync();
        // A get that fails gets no answer (an empty one would read as an empty roster), and the loop lives on.
        await Assert.ThrowsAnyAsync<NatsException>(async () => await f.App.RequestAsync<byte[], byte[]>(
            HubApi.RosterGet(Scope), [0xff, 0xff, 0xff], replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(1) }));
        var big = await f.App.RequestAsync<byte[], byte[]>(HubApi.RosterPut(Scope), new byte[PutPrecheck.MaxRecordBytes + 1]);
        Assert.False(PutResult.Parser.ParseFrom(big.Data).Ok);
        var empty = await f.App.RequestAsync<byte[], byte[]>(HubApi.RosterPut(Scope), [0x00]);
        Assert.False(PutResult.Parser.ParseFrom(empty.Data).Ok);
        var chunk = RosterChunk.Parser.ParseFrom((await f.App.RequestAsync<byte[], byte[]>(HubApi.RosterGet(Scope), new RosterGet().ToByteArray())).Data);
        Assert.NotEmpty(chunk.Records);
    }

    [Fact]
    public async Task AnOlderNodeRecordIsStoredAndTheLatestStillWins()
    {
        await using var f = await ApiFixture.StartAsync();
        var n = f.Scope.Roster.Node("node-n")!;
        var older = f.Records.NodeRecordBy(f.Records.Admin, "node-n", DeviceKind.Node, n.Mailbox, n.NKey, 0, "assistant");
        Assert.True((await ApiFixture.PutAsync(f.App, HubApi.RosterPut(Scope), older)).Ok);
        Assert.Equal(1, (await f.Roster.StateAsync()).ValidNode("node-n")!.EnrolledAtUnixMs);
    }

    [Fact]
    public async Task LeasesRenewTakeOverAfterTenMinutesAndAtOnceWhenTheHolderIsRevoked()
    {
        await using var f = await ApiFixture.StartAsync();
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.LeasePut(Scope), r);
        var first = f.Records.Lease("assistant", "node-v", 1, At(f, 10));
        Assert.True((await put(first)).Ok);
        Assert.True((await put(first)).Ok); // the same record again (sent to every hub): no change
        Assert.True((await put(f.Records.Lease("assistant", "node-v", 1, At(f, 10)))).Ok); // re-signed: the same record
        Assert.True((await put(f.Records.Lease("assistant", "node-v", 1, At(f, 20)))).Ok); // renewal
        Assert.False((await put(f.Records.Lease("assistant", "node-v", 1, At(f, 15)))).Ok); // not newer
        Assert.False((await put(f.Records.Lease("assistant", "node-n", 2, At(f, 4)))).Ok); // held, and node-n is not more preferred
        Assert.False((await put(f.Records.Lease("hub", "node-n", 9, At(f, 4)))).Ok); // role not allowed
        f.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.False((await put(f.Records.Lease("assistant", "node-n", 1, At(f, 4)))).Ok); // same epoch, another holder
        Assert.True((await put(f.Records.Lease("assistant", "node-n", 2, At(f, 4)))).Ok); // stale: taken over
        Assert.False((await put(f.Records.Lease("assistant", "node-v", 1, At(f, 30)))).Ok); // epoch went back

        var revoke = f.Records.Revocation("node-n", f.Scope.Mailboxes["node-n"], f.Scope.Keys["node-n"].Public);
        Assert.True((await ApiFixture.PutAsync(f.App, HubApi.RosterPut(Scope), revoke)).Ok);
        Assert.True((await put(f.Records.Lease("assistant", "node-v", 3, At(f, 4)))).Ok); // holder revoked: at once

        var got = await f.App.RequestAsync<byte[], byte[]>(HubApi.LeaseGet(Scope), new LeaseGet { Role = "assistant" }.ToByteArray());
        Assert.Equal("node-v", LeaseRecord.Parser.ParseFrom(SignedRecord.Parser.ParseFrom(got.Data).Record).HolderNode);
    }

    [Fact]
    public async Task AMorePreferredHubTakesTheRoleBackAndAStoreCatchesUpOnlyOverAnExpiredLease()
    {
        await using var f = await ApiFixture.StartAsync();
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.LeasePut(Scope), r);
        var order = f.Records.Root.Sign(RecordType.Scope, new ScopeRecord(ScopeRecord.Parser.ParseFrom(f.Records.ScopeRecord().Record))
        {
            Version = 2,
            Hubs = { "node-n", "node-v" },
        });
        Assert.True((await ApiFixture.PutAsync(f.App, HubApi.RosterPut(Scope), order)).Ok);

        Assert.True((await put(f.Records.Lease("assistant", "node-v", 4, At(f, 10)))).Ok); // an empty store takes any epoch
        Assert.True((await put(f.Records.Lease("assistant", "node-n", 5, At(f, 4)))).Ok); // fail-back while node-v's lease is fresh
        Assert.False((await put(f.Records.Lease("assistant", "node-v", 6, At(f, 20)))).Ok); // less preferred, fresh
        Assert.False((await put(f.Records.Lease("assistant", "node-v", 9, At(f, 30)))).Ok); // a jump never displaces a live holder
        Assert.True((await put(f.Records.Lease("assistant", "node-n", 7, At(f, 30)))).Ok); // the holder raises its own epoch
        Assert.False((await put(f.Records.Lease("assistant", "node-n", 7 + LeaseStore.MaxCatchUp + 1, At(f, 31)))).Ok); // capped
        f.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.True((await put(f.Records.Lease("assistant", "node-v", 9, At(f, 40)))).Ok); // expired: catches up to 9
        Assert.False((await put(f.Records.Lease("assistant", "node-v", 9, At(f, 35)))).Ok); // the same epoch needs a later renewal
    }

    [Fact]
    public async Task AfterAHealedPartitionThePreferredHolderFailsBackOnItsOwnStoreToo()
    {
        // This hub's store still holds A's (node-n's) fresh epoch 5; elsewhere B (node-v) took epoch 6 during the
        // partition. A reads 6, fences, and fails back with 7: its own store must take it, or nobody holds for 10 min.
        await using var f = await ApiFixture.StartAsync();
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.LeasePut(Scope), r);
        await SetOrder(f, "node-n", "node-v");
        Assert.True((await put(f.Records.Lease("assistant", "node-n", 5, At(f, 10)))).Ok);
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        var failBack = await put(f.Records.Lease("assistant", "node-n", 7, At(f, 20)));
        Assert.True(failBack.Ok, failBack.Reason);
    }

    [Fact]
    public async Task NoCatchUpCanPinTheEpochNearItsMaximum()
    {
        await using var f = await ApiFixture.StartAsync();
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.LeasePut(Scope), r);
        Assert.False((await put(f.Records.Lease("assistant", "node-v", LeaseStore.MaxCatchUp + 1, At(f, 5)))).Ok); // empty counts as 0
        Assert.True((await put(f.Records.Lease("assistant", "node-n", 4, At(f, 10)))).Ok);
        f.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.False((await put(f.Records.Lease("assistant", "node-v", LeaseStore.MaxEpoch, At(f, 10)))).Ok); // Q2b
        Assert.True((await put(f.Records.Lease("assistant", "node-v", 4 + LeaseStore.MaxCatchUp, At(f, 11)))).Ok);
        var revoke = f.Records.Revocation("node-v", f.Scope.Mailboxes["node-v"], f.Scope.Keys["node-v"].Public);
        Assert.True((await ApiFixture.PutAsync(f.App, HubApi.RosterPut(Scope), revoke)).Ok);
        Assert.True((await put(f.Records.Lease("assistant", "node-n", 5 + LeaseStore.MaxCatchUp, At(f, 20)))).Ok); // void: + 1
    }

    [Fact]
    public async Task ALessPreferredHubCannotDisplaceAFreshHolderByJumping()
    {
        await using var f = await ApiFixture.StartAsync();
        await SetOrder(f, "node-n", "node-v");
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.LeasePut(Scope), r);
        Assert.True((await put(f.Records.Lease("assistant", "node-n", 4, At(f, 10)))).Ok);
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False((await put(f.Records.Lease("assistant", "node-v", 6, At(f, 10)))).Ok); // Q1
    }

    // A renewal time close to the hub's clock, in the given order: the store refuses one that is far from it.
    private static long At(ApiFixture f, int ms) => f.Clock.GetUtcNow().ToUnixTimeMilliseconds() + ms;

    private static async Task SetOrder(ApiFixture f, params string[] hubs)
    {
        var order = f.Records.Root.Sign(RecordType.Scope, new ScopeRecord(ScopeRecord.Parser.ParseFrom(f.Records.ScopeRecord().Record))
        {
            Version = 2,
            Hubs = { hubs },
        });
        Assert.True((await ApiFixture.PutAsync(f.App, HubApi.RosterPut(Scope), order)).Ok);
    }

    [Fact]
    public async Task AReplayedRenewalDoesNotKeepADeadHoldersLease()
    {
        await using var f = await ApiFixture.StartAsync();
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.LeasePut(Scope), r);
        var renewal = f.Records.Lease("assistant", "node-v", 1, At(f, 10));
        Assert.True((await put(renewal)).Ok);
        for (var i = 0; i < 3; i++)
        {
            f.Clock.Advance(TimeSpan.FromMinutes(5));
            await put(renewal); // replayed by anyone who saw it
        }

        Assert.True((await put(f.Records.Lease("assistant", "node-n", 2, At(f, 4)))).Ok, "the replays must not refresh the lease");
    }

    [Fact]
    public async Task ANodeReSignedByAnotherAdminReplacesTheVoidedRecord()
    {
        await using var f = await ApiFixture.StartAsync();
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.RosterPut(Scope), r);
        Assert.True((await put(f.Records.AdminRecord(admin: f.Records.Admin2))).Ok);
        Assert.True((await put(f.Records.KeyRevocation(f.Records.Admin))).Ok);
        Assert.Null((await f.Roster.StateAsync()).ValidNode("node-n"));
        var n = f.Scope.Roster.Node("node-n")!;
        var resigned = f.Records.NodeRecordBy(f.Records.Admin2, "node-n", DeviceKind.Node, n.Mailbox, n.NKey, 1, [.. n.Roles]);
        var r = await put(resigned);
        Assert.True(r.Ok, r.Reason);
        Assert.NotNull((await f.Roster.StateAsync()).ValidNode("node-n"));
    }

    [Fact]
    public async Task AReEnrolmentMustRevokeTheOldKeyAsLoadLetsTheOlderRecordCountAgain()
    {
        await using var f = await ApiFixture.StartAsync();
        var put = (SignedRecord r) => ApiFixture.PutAsync(f.App, HubApi.RosterPut(Scope), r);
        var n = f.Scope.Roster.Node("node-n")!;
        var k1 = f.Records.Identities["node-n"];
        f.Records.Identities["node-n"] = new TestSigner(); // re-enrolled with a new key, the old one not revoked
        Assert.True((await put(f.Records.NodeRecordBy(f.Records.Admin, "node-n", DeviceKind.Node, n.Mailbox, n.NKey, 5))).Ok);
        Assert.True((await put(f.Records.Revocation("node-n", n.Mailbox, n.NKey))).Ok);
        var state = await f.Roster.StateAsync();
        Assert.Equal(k1.KeyIdHex, RosterState.Hex(state.ValidNode("node-n")!.KeyId)); // N3 drops the new key, N4 keeps the old

        f.Records.Identities["node-n"] = k1;
        Assert.True((await put(f.Records.Revocation("node-n", n.Mailbox, n.NKey))).Ok); // what re-enrolment does (1.7)
        Assert.Null((await f.Roster.StateAsync()).ValidNode("node-n"));
    }
}
