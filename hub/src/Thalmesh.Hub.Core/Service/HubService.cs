using System.Threading.Channels;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Mail;

namespace Thalmesh.Hub.Service;

/// <summary>
/// The hub service's roster loop: one reconcile at start, then one after every change to a scope's ROSTER bucket in
/// its hub-only account (debounced) and on a periodic tick as a safety net. A failed pass is logged and retried; it never stops the loop.
/// </summary>
public sealed class HubService
{
    private readonly HubReconciler reconciler;
    private readonly IReadOnlyDictionary<string, INatsKVContext> kv;
    private readonly Action<string> log;
    private readonly Channel<string> changes = Channel.CreateBounded<string>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Creates the loop; kv holds the KV context of each scope's hub-only account.</summary>
    public HubService(HubReconciler reconciler, IReadOnlyDictionary<string, INatsKVContext> kv, Action<string> log)
    {
        this.reconciler = reconciler;
        this.kv = kv;
        this.log = log;
    }

    /// <summary>Debounce after a roster change, so a burst of records makes one pass.</summary>
    public TimeSpan Debounce { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>The safety-net interval between passes without a change.</summary>
    public TimeSpan Tick { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Raised after every pass that succeeded.</summary>
    public event Action<ReconcileResult>? Reconciled;

    /// <summary>Runs until ct is cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var watchers = kv.Select(p => WatchAsync(p.Key, p.Value, ct)).ToList();
        changes.Writer.TryWrite("start");
        while (!ct.IsCancellationRequested)
        {
            using var tick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tick.CancelAfter(Tick);
            try
            {
                await changes.Reader.ReadAsync(tick.Token);
                await Task.Delay(Debounce, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // the periodic tick
            }
            catch (OperationCanceledException)
            {
                break;
            }

            changes.Reader.TryRead(out _);
            await PassAsync(ct);
        }

        await Task.WhenAll(watchers.Select(w => w.ContinueWith(_ => { }, TaskScheduler.Default)));
    }

    private async Task PassAsync(CancellationToken ct)
    {
        try
        {
            var r = await reconciler.ReconcileAsync(ct);
            if (r.ConfigChanged || r.RemovedConsumers.Count > 0 || r.KickedLeafs > 0)
            {
                log($"reconciled: config {(r.ConfigChanged ? "reloaded" : "unchanged")}, {r.KickedLeafs} leaf links closed, removed [{string.Join(", ", r.RemovedConsumers)}]");
            }

            foreach (var p in r.Problems)
            {
                log(p);
            }

            Reconciled?.Invoke(r);
        }
        catch (RosterIncompleteException e)
        {
            // Nothing to retry: the next ROSTER change (or the tick) tries again.
            log(e.Message);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log("reconcile failed, retrying: " + e.Message);
            changes.Writer.TryWrite("retry");
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private async Task WatchAsync(string scope, INatsKVContext ctx, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var store = await ctx.GetStoreAsync(HubBuckets.Roster, ct);
                changes.Writer.TryWrite(scope); // a (re)started watch may have missed changes: run a pass
                var opts = new NatsKVWatchOpts { MetaOnly = true, UpdatesOnly = true };
                await foreach (var _ in store.WatchAsync<byte[]>(opts: opts, cancellationToken: ct))
                {
                    changes.Writer.TryWrite(scope);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log($"ROSTER watch of {scope} failed, restarting: {e.Message}");
                await Task.Delay(TimeSpan.FromSeconds(2), ct).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }
}
