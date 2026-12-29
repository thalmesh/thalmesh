using System.Text;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>The first version's outbox tests: seq, lifecycle, bad entries, acks.</summary>
public sealed class OutboxStoreTests
{
    [Fact]
    public async Task Lifecycle_UnsentThenSentThenGoneOnAck()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        Assert.False((await h.GetAsync(e.Id))!.Sent);
        await h.PassAsync();
        Assert.True((await h.GetAsync(e.Id))!.Sent);
        await h.Sender.AckAsync("scope-a", "node-b", [e.Id]);
        Assert.Null(await h.GetAsync(e.Id));
        Assert.Null(await h.GetAsync("e99"));
    }

    [Fact]
    public async Task Add_IsIdempotentOnTheEnvelopeId()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        Assert.False(await h.Sender.AddAsync(e with { Kind = "other" }));
        h.Restart();
        Assert.False(await h.Sender.AddAsync(e));
        Assert.Equal("assistant.note", (await h.GetAsync(e.Id))!.Kind);
    }

    [Fact]
    public async Task Pending_GoesInSeqOrderAndABadEntryDoesNotBlock()
    {
        var h = new OutboxHarness();
        var ids = new List<string>();
        for (var i = 0; i < 11; i++)
        {
            ids.Add((await h.AddAsync()).Id);
        }

        await h.Bucket.PutAsync("zz-bad", Encoding.UTF8.GetBytes("{not json"));
        h.Restart();
        await h.PassAsync();
        Assert.Equal(ids, h.Publisher.Stored);
        Assert.Equal(["zz-bad"], (await h.Sender.StatusAsync()).Bad);
    }

    [Fact]
    public async Task Ack_OnlyFromTheAddressee()
    {
        var h = new OutboxHarness();
        var e = await h.AddAsync();
        await h.PassAsync();
        Assert.Equal(0, await h.Sender.AckAsync("scope-a", "node-c", [e.Id, "unknown"]));
        Assert.NotNull(await h.GetAsync(e.Id));
        Assert.Equal(2, (await h.Sender.StatusAsync()).Counters.AcksRefused);
        Assert.Equal(1, await h.Sender.AckAsync("scope-a", "node-b", [e.Id]));
    }

    [Fact]
    public async Task Ack_ForARoleOnlyFromItsHolder()
    {
        var h = new OutboxHarness();
        h.Authority.Holders["scope-a/assistant"] = "node-c";
        var e = await h.AddAsync(tweak: x => x with { AddressedTo = "role:assistant" });
        Assert.Equal(0, await h.Sender.AckAsync("scope-a", "node-b", [e.Id]));
        Assert.Equal(1, await h.Sender.AckAsync("scope-a", "node-c", [e.Id]));
    }

    [Fact]
    public async Task Expired_EntriesAreDroppedSentOrNot()
    {
        var h = new OutboxHarness();
        var once = await h.AddAsync(tweak: x => x with { DeadlineMs = x.EnqueuedAtMs + 600_000 });
        var normal = await h.AddAsync("other");
        h.Publisher.AlwaysFail.Add(once.Id);
        await h.PassAsync();

        h.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromMilliseconds(1));
        await h.PassAsync();
        Assert.Null(await h.GetAsync(once.Id));
        Assert.NotNull(await h.GetAsync(normal.Id));
        Assert.Equal(1, (await h.Sender.StatusAsync()).Counters.Expired);
    }
}
