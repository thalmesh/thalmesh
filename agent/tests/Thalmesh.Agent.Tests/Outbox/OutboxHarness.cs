using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>An outbox on in-memory buckets, a fake clock and a fake publisher. Restart() keeps the buckets.</summary>
internal sealed class OutboxHarness
{
    private readonly Dictionary<string, ulong> seqs = [];
    private int next;

    public OutboxHarness()
    {
        Sender = NewSender();
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public MemoryKvBucket Bucket { get; } = new("OUTBOX");

    public FakePublisher Publisher { get; } = new();

    public FakeAuthority Authority { get; } = new();

    public RecordingEvents Events { get; } = new();

    public OutboxOptions Options { get; } = new();

    public OutboxSender Sender { get; private set; }

    public OutboxStore Store => new(Bucket);

    /// <summary>A new sender on the same durable state: what an agent restart leaves.</summary>
    public void Restart() => Sender = NewSender();

    public void Advance(TimeSpan by) => Clock.Advance(by);

    public Task PassAsync() => Sender.PassAsync();

    /// <summary>Adds an entry to lane in scope scope-a, addressed to node-b; ids are e01, e02, ... in enqueue order.</summary>
    public async Task<OutboxEntry> AddAsync(string lane = "main", Func<OutboxEntry, OutboxEntry>? tweak = null)
    {
        next++;
        seqs[lane] = seqs.GetValueOrDefault(lane) + 1;
        var entry = new OutboxEntry
        {
            Id = "e" + next.ToString("D2", System.Globalization.CultureInfo.InvariantCulture),
            Scope = "scope-a",
            Subject = "scope-a.node.mbx0000000000b.in",
            Lane = lane,
            Seq = seqs[lane],
            Kind = "assistant.note",
            Envelope = [1, 2, 3],
            AddressedTo = "node-b",
            EnqueuedAtMs = Clock.GetUtcNow().ToUnixTimeMilliseconds(),
            DeadlineMs = Clock.GetUtcNow().AddDays(7).ToUnixTimeMilliseconds(),
        };
        entry = tweak?.Invoke(entry) ?? entry;
        Assert.True(await Sender.AddAsync(entry));
        return entry;
    }

    public Task<OutboxEntry?> GetAsync(string id) => Store.GetAsync("scope-a", id);

    /// <summary>Advances by the given step and runs a pass, n times.</summary>
    public async Task StepAsync(TimeSpan by, int n = 1)
    {
        for (var i = 0; i < n; i++)
        {
            Advance(by);
            await PassAsync();
        }
    }

    private OutboxSender NewSender() => new(new OutboxStore(Bucket), Publisher, Authority, Clock, Options, Events);
}
