using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>A pass waiting on a slow hub must not hold up a local send (its QUEUED reply has a 3 s budget).</summary>
public sealed class PublishOutsideGateTests
{
    [Fact]
    public async Task Add_CompletesWhileAPassWaitsOnAPublish()
    {
        var publisher = new StalledPublisher();
        var sender = new OutboxSender(new OutboxStore(new MemoryKvBucket("OUTBOX")), publisher, new FakeAuthority(), new FakeTimeProvider());
        await sender.AddAsync(Entry("e01"));
        var pass = sender.PassAsync();
        await publisher.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(await sender.AddAsync(Entry("e02")).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, await sender.AckAsync("scope-a", "node-b", ["e01"]).WaitAsync(TimeSpan.FromSeconds(5)));

        publisher.Release.SetResult(PublishOutcome.Stored);
        await pass.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null((await sender.EntriesAsync()).FirstOrDefault(e => e.Id == "e01"));
    }

    private static OutboxEntry Entry(string id) => new()
    {
        Id = id,
        Scope = "scope-a",
        Subject = "scope-a.node.mbx0000000000b.in",
        Lane = id,
        Seq = 1,
        Envelope = [1],
        AddressedTo = "node-b",
        DeadlineMs = long.MaxValue,
    };

    private sealed class StalledPublisher : IEnvelopePublisher
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<PublishOutcome> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PublishOutcome> PublishAsync(string subject, string msgId, byte[] envelope, CancellationToken ct)
        {
            Entered.TrySetResult();
            return msgId == "e01" ? Release.Task : Task.FromResult(PublishOutcome.Stored);
        }
    }
}
