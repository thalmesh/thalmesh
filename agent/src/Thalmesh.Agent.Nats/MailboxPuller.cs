using System.Globalization;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Receive;

namespace Thalmesh.Agent.Nats;

/// <summary>
/// Pulls this node's mailbox (consumer mb-&lt;mailbox&gt;) and the role mailboxes it holds (role-&lt;role&gt;) from the
/// MAIL stream of every hub of each scope that answers, through the leaf with the hub's JetStream domain
/// (contracts 3.1, 3.2). A message is acked to its hub after the receiver filed it (or dropped it by a rule) and its
/// e2e ack was sent; a storage error leaves it unacked, so the hub delivers it again. Hubs are independent: an envelope stored on two
/// hubs is pulled twice and the second copy is a duplicate.
/// </summary>
public sealed class MailboxPuller(IRosters rosters, IReadOnlyList<string> scopes, Func<string, INatsConnection> connections, IMailHandler receiver, Func<string, string> hubDomain, IAgentLog log)
{
    private readonly Dictionary<(string Scope, string Hub, string Consumer), INatsJSConsumer> consumers = [];
    private readonly HashSet<(string Scope, string Hub, string Consumer)> failing = [];
    private readonly Dictionary<string, long> failures = new(StringComparer.Ordinal);
    private readonly Dictionary<INatsJSConsumer, long> proved = [];

    /// <summary>Failed pulls per scope since start (every failure counts, though each is logged only once).</summary>
    public IReadOnlyDictionary<string, long> Failures
    {
        get
        {
            lock (failures)
            {
                return new Dictionary<string, long>(failures);
            }
        }
    }

    /// <summary>Messages taken per fetch.</summary>
    public int Batch { get; init; } = 100;

    /// <summary>
    /// Longest wait for a hub's next answer to a pull. A pull whose answer was lost with the link (this machine slept)
    /// is given up after this and made again; the client library has no limit of its own for a no-wait fetch.
    /// </summary>
    public TimeSpan AnswerWait { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How often an empty mailbox asks its hub for a real answer.</summary>
    public TimeSpan ProofEvery { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Pulls until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var got = 0;
            foreach (var scope in scopes)
            {
                got += await PullScopeAsync(scope, ct);
            }

            if (got == 0)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), ct);
            }
        }
    }

    /// <summary>One round over every hub and consumer of a scope; returns the messages handled.</summary>
    public async Task<int> PullScopeAsync(string scope, CancellationToken ct)
    {
        var roster = rosters.For(scope);
        var self = roster?.Node(roster.Self);
        if (roster is null || self is null)
        {
            return 0;
        }

        var names = new List<string> { "mb-" + self.Mailbox };
        names.AddRange(self.Roles.Where(r => roster.RoleHolder(r)?.Id == self.Id).Select(r => "role-" + r));
        var got = 0;
        foreach (var hub in roster.Hubs)
        {
            foreach (var name in names)
            {
                got += await PullAsync(scope, hub, name, ct);
            }
        }

        return got;
    }

    private async Task<int> PullAsync(string scope, string hub, string name, CancellationToken ct)
    {
        var key = (scope, hub, name);
        try
        {
            if (!consumers.TryGetValue(key, out var consumer))
            {
                var js = new NatsJSContext(connections(scope), new NatsJSOpts(connections(scope).Opts, domain: hubDomain(hub)));
                consumer = await js.GetConsumerAsync("MAIL", name, ct);
                consumers[key] = consumer;
            }

            var (n, lost) = await PullBatchAsync(scope, consumer, ct);
            if (lost)
            {
                // No answer within AnswerWait: the pull was lost with the link (a sleep), which is expected. Its
                // messages come again after ack_wait; the pull is made again with a fresh consumer handle.
                consumers.Remove(key);
                log.Info(string.Create(CultureInfo.InvariantCulture, $"pull {scope}/{hub}/{name} got no answer in {AnswerWait.TotalSeconds:0} s, pulling again"));
            }
            else if (failing.Remove(key))
            {
                log.Recovered("pull " + scope + "/" + hub + "/" + name);
            }

            return n;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // A hub that is away, or a store error: forget the consumer and let the next round try again. Every
            // failure is logged once when a consumer starts failing (not on every round while a hub stays away),
            // and its recovery is logged too.
            consumers.Remove(key);
            lock (failures)
            {
                failures[scope] = failures.GetValueOrDefault(scope) + 1;
            }

            if (failing.Add(key))
            {
                log.LoopFailed("pull " + scope + "/" + hub + "/" + name, e, TimeSpan.Zero);
            }

            return 0;
        }
    }

    // Asks the hub about the consumer, at most every ProofEvery; throws when it does not answer.
    private async Task<bool> ProveAsync(INatsJSConsumer consumer, CancellationToken ct)
    {
        var now = Environment.TickCount64;
        if (proved.TryGetValue(consumer, out var last) && now - last < ProofEvery.TotalMilliseconds)
        {
            return false;
        }

        await consumer.RefreshAsync(ct);
        proved[consumer] = now;
        return true;
    }

    // Every message of the batch is filed first, then the e2e acks go out, and only then the mailbox acks: a crash
    // before the e2e acks leaves the messages unacked, so the hub redelivers and they are re-acked. A failure while
    // handling one message still flushes and acks the ones handled before it.
    // Lost is true only when the wait for the hub's answer timed out, not for a failure while handling a message.
    private async Task<(int Handled, bool Lost)> PullBatchAsync(string scope, INatsJSConsumer consumer, CancellationToken ct)
    {
        var handled = new List<INatsJSMsg<byte[]>>();
        var lost = false;
        using var answer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        answer.CancelAfter(AnswerWait);
        try
        {
            var opts = new NatsJSFetchOpts { MaxMsgs = Batch };
            await foreach (var msg in consumer.FetchNoWaitAsync(opts, NatsRawSerializer<byte[]>.Default, answer.Token))
            {
                // Only the wait for the hub is limited, not the work on a message.
                answer.CancelAfter(Timeout.InfiniteTimeSpan);
                if (handled.Count == 0)
                {
                    await receiver.HeardAsync(scope, false, ct);
                }

                await receiver.HandleAsync(msg.Subject, msg.Data ?? [], ct);
                handled.Add(msg);
                answer.CancelAfter(AnswerWait);
            }

            // A no-wait fetch ends with nothing also when the hub is gone: then only a request it answers counts.
            if (handled.Count == 0 && await ProveAsync(consumer, answer.Token))
            {
                await receiver.HeardAsync(scope, false, ct);
                await receiver.HeardAsync(scope, true, ct);
            }
            else if (handled.Count > 0 && handled.Count < Batch)
            {
                await receiver.HeardAsync(scope, true, ct);
            }
        }
        catch (OperationCanceledException) when (answer.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            lost = true;
        }
        finally
        {
            if (handled.Count > 0)
            {
                await receiver.FlushAcksAsync(ct);
                foreach (var msg in handled)
                {
                    await msg.AckAsync(cancellationToken: ct);
                }
            }
        }

        return (handled.Count, lost);
    }
}
