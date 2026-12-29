using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Send;

namespace Thalmesh.Agent.Receive;

/// <summary>
/// Collects end-to-end acks per (scope, sender node) and sends each batch when it holds 256 ids or its oldest id
/// waited 2 s (contracts 3.2). An id already waiting in a batch is not added twice (v1's ack dedup). Acks are
/// published directly: a lost ack makes the sender resend, and its duplicate is acked again.
/// </summary>
public sealed class AckBatcher(EnvelopeFactory factory, IEnvelopePublisher publisher, TimeProvider clock)
{
    /// <summary>Most ids in one DeliveryAck.</summary>
    public const int MaxIds = 256;

    /// <summary>Longest wait of an id before its batch goes.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(2);

    private readonly Dictionary<(string Scope, string Node), AckBatch> batches = [];
    private readonly Lock gate = new();

    /// <summary>Acks sent, ids acked, batches that could not be sealed (no key) or published.</summary>
    public (long Sent, long Ids, long Failed) Totals { get; private set; }

    /// <summary>Queues an ack of id for node in scope.</summary>
    public void Add(string scope, string node, byte[] id)
    {
        lock (gate)
        {
            if (!batches.TryGetValue((scope, node), out var batch))
            {
                batch = new AckBatch(clock.GetUtcNow());
                batches[(scope, node)] = batch;
            }

            batch.Ids.Add(Convert.ToHexStringLower(id));
        }
    }

    /// <summary>Sends every batch that is full or old enough (all of them when force).</summary>
    public async Task FlushAsync(bool force = false, CancellationToken ct = default)
    {
        foreach (var ((scope, node), ids) in TakeDue(force))
        {
            foreach (var chunk in ids.Chunk(MaxIds))
            {
                var entry = factory.CreateAck(scope, node, chunk.Select(Convert.FromHexString));
                var outcome = entry is null
                    ? PublishOutcome.Final
                    : await publisher.PublishAsync(entry.Subject, entry.Id, entry.Envelope, ct);
                Totals = outcome == PublishOutcome.Stored
                    ? (Totals.Sent + 1, Totals.Ids + chunk.Length, Totals.Failed)
                    : (Totals.Sent, Totals.Ids, Totals.Failed + 1);
            }
        }
    }

    private List<((string, string) Target, List<string> Ids)> TakeDue(bool force)
    {
        var now = clock.GetUtcNow();
        lock (gate)
        {
            var due = batches.Where(b => force || b.Value.Ids.Count >= MaxIds || now - b.Value.Since >= MaxWait).ToList();
            foreach (var b in due)
            {
                batches.Remove(b.Key);
            }

            return [.. due.Select(b => (b.Key, b.Value.Ids.ToList()))];
        }
    }
}
