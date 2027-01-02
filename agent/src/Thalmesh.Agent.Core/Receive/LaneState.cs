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

    private readonly Dictionary<ulong, long> deadlines = [];

    public LaneTracker Tracker { get; private set; } = new(floor);

    public Dictionary<ulong, string> Waiting { get; } = [];

    public Queue<ReadyStep> Ready { get; } = new();

    /// <summary>Hands the tracker a filed envelope and queues what that released.</summary>
    public void Offer(ulong seq, string key, long deadline, long now)
    {
        Waiting[seq] = key;
        deadlines[seq] = deadline;
        Release(Tracker.Offer(seq, deadline, now));
    }

    /// <summary>Starts the gap waits anew, as if everything held back had arrived at now.</summary>
    public void Restart(long now)
    {
        var held = Waiting.Keys.Order().ToList();
        Tracker = new LaneTracker(Tracker.Floor);
        foreach (var seq in held)
        {
            Release(Tracker.Offer(seq, deadlines[seq], now));
        }
    }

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
                deadlines.Remove(step.Seq);
            }

            Ready.Enqueue(step);
        }
    }
}
