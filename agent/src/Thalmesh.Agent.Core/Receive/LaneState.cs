using Thalmesh.Messaging.Rules;

namespace Thalmesh.Agent.Receive;

/// <summary>
/// An ordered (scope, sender node, lane) in memory. The tracker decides the order and the gap skips; what it
/// releases goes to Ready, which is delivered strictly from its head. Waiting maps seqs held behind a gap to their
/// INBOX keys.
/// </summary>
internal sealed class LaneState(string scope, string node, string lane, ulong floor)
{
    public string Scope => scope;

    public string Node => node;

    public string Key { get; } = LaneStore.Key(scope, node, lane);

    public LaneTracker Tracker { get; } = new(floor);

    public Dictionary<ulong, string> Waiting { get; } = [];

    public Queue<ReadyStep> Ready { get; } = new();

    /// <summary>Queues what an Offer or Tick released, skips and deliveries merged in seq order.</summary>
    public void Release(LaneResult result)
    {
        var steps = result.Skip.Select(r => new ReadyStep(r.From, null, r))
            .Concat(result.Deliver.Select(seq => new ReadyStep(seq, Waiting[seq], null)))
            .OrderBy(s => s.Seq);
        foreach (var step in steps)
        {
            if (step.Key is not null)
            {
                Waiting.Remove(step.Seq);
            }

            Ready.Enqueue(step);
        }
    }
}
