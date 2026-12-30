using Thalmesh.Agent.Receive;
using Thalmesh.Agent.Storage;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Receive;

/// <summary>
/// Delivery from the head of a lane (contracts 2.3), recovery after a crash at every step, and the checks a filed
/// Body passes again when it is delivered (expiry, revoked sender).
/// </summary>
public sealed class ReceiverRecoveryTests
{
    [Fact]
    public async Task AFiledUndeliveredBody_IsDeliveredAfterARestartBeforeLaterSeqs()
    {
        var h = new ReceiveHarness();
        var e = await SeqsAsync(h, 4);
        await h.HandleAsync(e[0]);
        await h.HandleAsync(e[1]);
        h.Delivery.Throw = new IOException("crash after filing, before delivery");
        await Assert.ThrowsAsync<IOException>(() => h.HandleAsync(e[2]));
        Assert.NotEqual(0, h.InboxBucket.Count);

        h.Restart();
        h.Delivery.Throw = null;
        await h.TickAsync(TimeSpan.FromSeconds(1));
        await h.HandleAsync(e[3]);
        Assert.Equal([1UL, 2UL, 3UL, 4UL], h.Delivery.Seqs);
    }

    [Fact]
    public async Task ARefusal_StopsTheLaneAndALaterSeqWaitsBehindIt()
    {
        var h = new ReceiveHarness();
        var e = await SeqsAsync(h, 3);
        h.Delivery.AcceptOnly = 1;
        foreach (var bytes in e)
        {
            await h.HandleAsync(bytes);
        }

        Assert.Equal([1UL], h.Delivery.Seqs);
        Assert.Equal(1UL, await FloorAsync(h));

        h.Delivery.AcceptOnly = null;
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal([1UL, 2UL, 3UL], h.Delivery.Seqs);
        Assert.Equal(3UL, await FloorAsync(h));
    }

    [Fact]
    public async Task AThrowingDelivery_StrandsNothing()
    {
        var h = new ReceiveHarness();
        var e = await SeqsAsync(h, 2);
        h.Delivery.Throw = new IOException("connection lost");
        await Assert.ThrowsAsync<IOException>(() => h.HandleAsync(e[0]));
        h.Delivery.Throw = null;

        await h.HandleAsync(e[1]);
        Assert.Equal([1UL, 2UL], h.Delivery.Seqs);
    }

    [Fact]
    public async Task AFailingInboxRead_StrandsNothingAndRecoveryRetries()
    {
        var h = new ReceiveHarness();
        var e = await SeqsAsync(h, 2);
        h.Delivery.Down = true;
        await h.HandleAsync(e[0]);
        h.Delivery.Down = false;
        h.InboxBucket.FailReads = new IOException("disk");
        await Assert.ThrowsAsync<IOException>(() => h.TickAsync(TimeSpan.FromSeconds(1)));

        h.Restart();
        await Assert.ThrowsAsync<IOException>(() => h.TickAsync(TimeSpan.FromSeconds(1)));
        h.InboxBucket.FailReads = null;
        await h.TickAsync(TimeSpan.FromSeconds(1));
        await h.HandleAsync(e[1]);
        Assert.Equal([1UL, 2UL], h.Delivery.Seqs);
    }

    [Fact]
    public async Task ACrashAfterTheFloorBeforeTheMark_RedeliversAndTheLaneGoesOn()
    {
        var h = new ReceiveHarness();
        var e = await SeqsAsync(h, 2);
        h.Delivery.Down = true;
        await h.HandleAsync(e[0]);
        h.Delivery.Down = false;
        h.InboxBucket.FailWrites = new IOException("crash");
        await Assert.ThrowsAsync<IOException>(() => h.TickAsync(TimeSpan.FromSeconds(1)));
        Assert.Equal(1UL, await FloorAsync(h));

        h.InboxBucket.FailWrites = null;
        h.Restart();
        await h.TickAsync(TimeSpan.FromSeconds(1));
        await h.HandleAsync(e[1]);
        Assert.Equal([1UL, 1UL, 2UL], h.Delivery.Seqs);
    }

    [Fact]
    public async Task ASenderRevokedBeforeDelivery_IsNotDeliveredAndTheLaneGoesOn()
    {
        var h = new ReceiveHarness();
        var e = await SeqsAsync(h, 1);
        h.Delivery.Down = true;
        await h.HandleAsync(e[0]);
        h.Roster.Revoked("node-b");
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.FromSeconds(1));

        Assert.Empty(h.Delivery.Delivered);
        Assert.Equal(1, h.Receiver.Counters.Dropped["sender revoked before delivery"]);
        Assert.Equal(1UL, await FloorAsync(h));
    }

    [Fact]
    public async Task ABodyThatExpiresWhileWaiting_IsNotDelivered()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync(tweak: b => b.ExpiresAtUnixMs = b.SentAtUnixMs + 60_000);
        h.Delivery.Down = true;
        await h.HandleAsync(bytes);
        h.Clock.Advance(TimeSpan.FromMinutes(3) + TimeSpan.FromMilliseconds(1));
        h.Delivery.Down = false;
        await h.TickAsync(TimeSpan.Zero);

        Assert.Empty(h.Delivery.Delivered);
        Assert.Equal(1, h.Receiver.Counters.Dropped["expired before delivery"]);
    }

    [Fact]
    public async Task Expiry_UsesTheBodysExactTimeNotTheHeadersRoundedMinute()
    {
        var h = new ReceiveHarness();
        var (bytes, body) = await h.FromBAsync(tweak: b => b.ExpiresAtUnixMs = b.SentAtUnixMs + 30_000);
        h.Clock.Advance(TimeSpan.FromSeconds(30) + TimeSpan.FromMinutes(2) + TimeSpan.FromMilliseconds(1));
        Assert.Equal(ReceiveOutcome.Dropped, await h.HandleAsync(bytes));
        Assert.Equal(1, h.Receiver.Counters.Dropped["expired"]);
        Assert.True(body.ExpiresAtUnixMs % 60_000 != 0);
    }

    [Fact]
    public async Task ARoleDestination_IsFiledAndDelivered()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync(tweak: b => b.Destination = new Destination { Role = "assistant" });
        Assert.Equal(ReceiveOutcome.Filed, await h.HandleAsync(bytes, "scope-a.role.assistant.in"));
        Assert.Single(h.Delivery.Delivered);

        var (other, _) = await h.FromBAsync("other", tweak: b => b.Destination = new Destination { Role = "assistant" });
        Assert.Equal(ReceiveOutcome.Dropped, await h.HandleAsync(other, "scope-a.role.hub.in"));
    }

    [Fact]
    public async Task ASignerOtherThanBodyNode_IsDropped()
    {
        var h = new ReceiveHarness();
        h.Crypto.ReportSigner = "node-c";
        var (bytes, _) = await h.FromBAsync();
        Assert.Equal(ReceiveOutcome.Dropped, await h.HandleAsync(bytes));
        Assert.Equal(1, h.Receiver.Counters.Dropped["signer is not body.node"]);
        Assert.Equal(0, h.InboxBucket.Count);
    }

    private static async Task<byte[][]> SeqsAsync(ReceiveHarness h, int n)
    {
        var list = new List<byte[]>();
        for (var i = 0; i < n; i++)
        {
            list.Add((await h.FromBAsync()).Bytes);
        }

        return [.. list];
    }

    private static async Task<ulong> FloorAsync(ReceiveHarness h) =>
        (await new LaneStore(h.LanesBucket).GetAsync("scope-a.node-b.main")).Floor;
}
