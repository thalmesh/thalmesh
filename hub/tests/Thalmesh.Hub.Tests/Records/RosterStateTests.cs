using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Identity.Roster;
using Thalmesh.Hub.Records;
using Thalmesh.Hub.Service;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>What the hub keeps around the library's evaluation: the host-wide user check, locks and caching.</summary>
public sealed class RosterStateTests
{
    private const string Nk1 = "UATYBJ32ZYYK64CWHDKAQPG3MSV6AKVG325AON76FT2TBQRHU24Z3ZWG";
    private const string Nk2 = "UB3EJLMVOOKOFF6OPATJTHLKS6MGRHRYI62CPYNMXDSWA627GIGBNVOL";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReissuedAdminsUserIsTakenOnTheWholeHost(bool reissueLast)
    {
        var a = new TestRoster("scope-a");
        var bookA = new RosterBook(a.Verifier());
        var first = a.AdminRecord(Nk1);
        var reissued = a.Root.Sign(RecordType.Admin, new AdminRecord(AdminRecord.Parser.ParseFrom(first.Record)) { NatsUser = Nk2, IssuedAtUnixMs = 2 });
        Put(bookA, a.ScopeRecord("node-a"));
        foreach (var r in reissueLast ? new[] { first, reissued } : [reissued, first])
        {
            Assert.True(Put(bookA, r).Ok);
        }

        Assert.Equal(Nk2, bookA.State.ValidAdmin(RosterState.Hex(ByteString.CopyFrom(a.Admin.KeyId)))!.NatsUser);

        var b = new TestRoster("scope-b");
        var host = new HostUsers([]);
        host.Add("scope-a", () => bookA.State);
        var bookB = new RosterBook(new RecordVerifier("scope-b", b.Root.Point, host: host));
        Put(bookB, b.ScopeRecord("node-b"));
        Put(bookB, b.AdminRecord());
        var counted = Put(bookB, b.NodeRecord("node-b", "n6sia6tfe732nvp7jrq5", Nk2)); // the user that counts
        var older = Put(bookB, b.NodeRecord("node-c", "u7rosnvdbooylckkh5sf", Nk1)); // the older one
        Assert.False(counted.Ok);
        Assert.False(older.Ok);
        Assert.Contains("elsewhere on this hub", counted.Reason, StringComparison.Ordinal);
        Assert.Contains("elsewhere on this hub", older.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEpochKeyFromTheFutureAfterAClockStepBackCountsOnceItsTimeComes()
    {
        var t = new TestRoster("s1");
        var start = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        var fast = new FakeTimeProvider(start + TimeSpan.FromMinutes(10)); // the clock that ran fast when it was put
        var stored = new RosterBook(new RecordVerifier("s1", t.Root.Point, fast));
        Put(stored, t.ScopeRecord("hub-1"));
        Put(stored, t.AdminRecord());
        Put(stored, t.NodeRecord("node-b", "n6sia6tfe732nvp7jrq5", Nk1));
        var createdAt = fast.GetUtcNow().ToUnixTimeMilliseconds();
        Assert.True(Put(stored, t.EpochRecord("node-b", "node-b", createdAt)).Ok);

        var clock = new FakeTimeProvider(start); // the corrected clock after a restart
        var book = new RosterBook(new RecordVerifier("s1", t.Root.Point, clock));
        foreach (var (key, revision, record) in stored.Entries)
        {
            book.Set(key, revision, record);
        }

        var state = book.State;
        Assert.Null(state.CurrentEpoch("node-b")); // E3: from the future
        var before = state.Roster;
        clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(RosterLoader.SkewMs + 1));
        Assert.Same(before, state.Roster); // not yet: no evaluation again
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(createdAt, state.CurrentEpoch("node-b")!.CreatedAtUnixMs);
        var after = state.Roster;
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Same(after, state.Roster); // nothing in the future any more: evaluated once, then kept
    }

    [Fact]
    public async Task APutsRootRevocationCheckDoesNotWaitForARunningEvaluation()
    {
        var t = new TestRoster("s1");
        using var clock = new GateClock();
        var book = new RosterBook(new RecordVerifier("s1", t.Root.Point, clock));
        Put(book, t.ScopeRecord("hub-1"));
        Put(book, t.AdminRecord());
        var state = book.State;
        var reader = Task.Run(() => state.Roster);
        await clock.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); // the evaluation runs and holds its lock
        var put = Task.Run(() => state.RootRevoked(RosterState.Hex(ByteString.CopyFrom(t.Admin.KeyId))));
        try
        {
            Assert.False(await put.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.False(reader.IsCompleted);
        }
        finally
        {
            clock.Release.Set();
        }

        Assert.Same(await reader, state.Roster); // evaluated once, then kept
        Assert.Equal(1, clock.Reads);
    }

    [Theory]
    [InlineData("not base64")]
    [InlineData("AAAA")]
    [InlineData("BAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    public async Task AScopeWithABrokenRootKeyDoesNotOpen(string root)
    {
        var o = new ServiceScope { Scope = "s1", SeedFile = "/nonexistent", StateSeedFile = "/nonexistent", RootPublicKey = root };
        var e = await Assert.ThrowsAsync<InvalidDataException>(
            () => HubScope.OpenAsync("nats://127.0.0.1:1", o, TimeProvider.System, new HostUsers([]), _ => { }, CancellationToken.None));
        Assert.Contains("root_public_key", e.Message, StringComparison.Ordinal);
    }

    private static VerifyResult Put(RosterBook book, SignedRecord record)
    {
        var (verdict, outcome) = book.Check(record);
        if (verdict.Ok && outcome == PutOutcome.Stored)
        {
            book.Set(verdict.Key, book.Revision + 1, record);
        }

        return verdict;
    }
}
