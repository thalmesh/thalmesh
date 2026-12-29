using Google.Protobuf;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Receive;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Receive;

/// <summary>The first version's duplicate, ack and cutover tests: filing, dedup, acks.</summary>
public sealed class DedupAndAckTests
{
    [Fact]
    public async Task Filed_IsDeliveredOnceAndAckedWithinTwoSeconds()
    {
        var h = new ReceiveHarness();
        var (bytes, body) = await h.FromBAsync();

        Assert.Equal(ReceiveOutcome.Filed, await h.HandleAsync(bytes));
        Assert.Single(h.Delivery.Delivered);
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Empty(h.AcksToB());
        await h.TickAsync(TimeSpan.FromSeconds(1));
        Assert.Equal([[ReceiveHarness.Hex(body)]], h.AcksToB());
    }

    [Fact]
    public async Task Duplicates_AreDeliveredOnceAndAckedAgainButOncePerBatch()
    {
        var h = new ReceiveHarness();
        var (bytes, body) = await h.FromBAsync();
        Assert.Equal(ReceiveOutcome.Filed, await h.HandleAsync(bytes));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(ReceiveOutcome.Duplicate, await h.HandleAsync(bytes));
        }

        await h.TickAsync(TimeSpan.FromSeconds(2));
        Assert.Single(h.Delivery.Delivered);
        Assert.Equal([[ReceiveHarness.Hex(body)]], h.AcksToB());

        Assert.Equal(ReceiveOutcome.Duplicate, await h.HandleAsync(bytes));
        await h.TickAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2, h.AcksToB().Count);
        Assert.Single(h.Delivery.Delivered);
    }

    [Fact]
    public async Task Duplicate_IsAckedAgainAfterARestart()
    {
        var h = new ReceiveHarness();
        var (bytes, _) = await h.FromBAsync();
        await h.HandleAsync(bytes);
        h.Restart();
        Assert.Equal(ReceiveOutcome.Duplicate, await h.HandleAsync(bytes));
        Assert.Single(h.Delivery.Delivered);
    }

    [Fact]
    public async Task Acks_ForManyEnvelopesGoInBatchesOfAtMost256()
    {
        var h = new ReceiveHarness();
        for (var i = 0; i < 300; i++)
        {
            await h.HandleAsync((await h.FromBAsync("bulk", unordered: true)).Bytes);
        }

        await h.TickAsync(TimeSpan.FromSeconds(2));
        Assert.Equal([256, 44], h.AcksToB().Select(a => a.Count));
    }

    [Fact]
    public async Task AckFromTheAddressee_RemovesTheOutboxEntry()
    {
        var h = new ReceiveHarness();
        await h.Outbox.AddAsync(Entry("0011", "node-b"));
        var ack = await AckFromBAsync(h, "0011");

        Assert.Equal(ReceiveOutcome.Ack, await h.HandleAsync(ack));
        Assert.Null(await new OutboxStore(h.OutboxBucket).GetAsync("scope-a", "0011"));
        await h.TickAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(h.AcksToB());
    }

    [Fact]
    public async Task AckFromAnotherNode_IsRefused()
    {
        var h = new ReceiveHarness();
        await h.Outbox.AddAsync(Entry("0022", "node-c"));
        await h.HandleAsync(await AckFromBAsync(h, "0022"));
        Assert.NotNull(await new OutboxStore(h.OutboxBucket).GetAsync("scope-a", "0022"));
        Assert.Equal(1, (await h.Outbox.StatusAsync()).Counters.AcksRefused);
    }

    [Fact]
    public async Task ABodyFromTheAddressee_IsItsSignOfLife()
    {
        var h = new ReceiveHarness();
        await h.Outbox.AddAsync(Entry("0033", "node-b"));
        await h.Outbox.PassAsync();
        h.Clock.Advance(TimeSpan.FromMinutes(3));
        await h.HandleAsync((await h.FromBAsync()).Bytes);
        await h.Outbox.PassAsync();
        Assert.Equal(2, h.AckPublisher.StoredOf("0033"));
    }

    private static async Task<byte[]> AckFromBAsync(ReceiveHarness h, string idHex)
    {
        var (bytes, _) = await h.FromBAsync("ack", unordered: true, b =>
        {
            b.Kind = "ack";
            b.Payload = new DeliveryAck { EnvelopeIds = { ByteString.CopyFrom(Convert.FromHexString(idHex)) } }.ToByteString();
        });
        return bytes;
    }

    private static OutboxEntry Entry(string id, string to) => new()
    {
        Id = id,
        Scope = "scope-a",
        Subject = "scope-a.node.mbx0000000000b.in",
        Lane = "main",
        Seq = 1,
        Envelope = [1],
        AddressedTo = to,
        DeadlineMs = long.MaxValue,
    };
}
