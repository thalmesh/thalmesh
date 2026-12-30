using System.Collections.Concurrent;
using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Lease;

/// <summary>
/// Lets the hubs of a scope agree on the leases of every role but their own (contract 3.3). One hub decides a put: the
/// first in the ScopeRecord's order that answers. Every other hub forwards the put to it, once, and takes over the
/// lease it then holds. Every 10 seconds each hub also reads these leases from all others and keeps the one that
/// <see cref="LeaseOrder"/> prefers. Leases are only ever read from a hub, never taken as a copy that someone sends, so
/// no node can use this path to displace a live holder.
/// </summary>
public sealed class RoleLeaseShare
{
    /// <summary>The header of a forwarded put. It only ever stops a put from being forwarded, so it needs no trust.</summary>
    public const string ForwardedHeader = "Thalmesh-Forwarded-By";

    /// <summary>How long a hub waits for the deciding hub; an agent waits 2 seconds for its own hub.</summary>
    public static readonly TimeSpan ForwardTimeout = TimeSpan.FromSeconds(1);

    private readonly string scope;
    private readonly IPeerRequests links;
    private readonly Func<RosterState> state;
    private readonly Func<SignedRecord, CancellationToken, Task<bool>> merge;
    private readonly TimeProvider clock;
    private readonly Action<string> log;
    private readonly ConcurrentDictionary<string, bool> reachable = new(StringComparer.Ordinal);
    private volatile bool ready;

    /// <summary>Creates the share for one scope; merge keeps a lease read from another hub if it is to replace the stored one.</summary>
    public RoleLeaseShare(
        string scope,
        IPeerRequests links,
        Func<RosterState> state,
        Func<SignedRecord, CancellationToken, Task<bool>> merge,
        TimeProvider clock,
        Action<string> log)
    {
        this.scope = scope;
        this.links = links;
        this.state = state;
        this.merge = merge;
        this.clock = clock;
        this.log = log;
    }

    /// <summary>The time between two rounds of reading the other hubs' leases.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// What another hub says to this put, or null when this hub decides. A put that was forwarded here is never
    /// forwarded again: two hubs with different ScopeRecords could otherwise send it in a circle.
    /// </summary>
    public async Task<PutResult?> DecideElsewhereAsync(SignedRecord record, string role, bool forwarded, CancellationToken ct)
    {
        if (!ready)
        {
            return Retry("this hub has not read the other hubs' leases yet");
        }

        foreach (var (hub, conns) in links.Targets().TakeWhile(t => t.Hub != links.Self).Where(t => reachable.ContainsKey(t.Hub)))
        {
            if (forwarded)
            {
                return Retry($"{hub} decides, not this hub");
            }

            if (await FirstAnswerAsync(conns, HubApi.LeasePut(scope), record.ToByteArray(), Parse, ct) is not { } result)
            {
                reachable.TryRemove(hub, out _);
                log($"role leases: {hub} did not answer within {ForwardTimeout.TotalSeconds:0} s; deciding without it until it is read again");
                continue;
            }

            // The agent reads the lease back from this hub, so it must see what the deciding hub holds now.
            if (await FirstAnswerAsync(conns, HubApi.LeaseGet(scope), Request(role), r => r, ct) is { } held)
            {
                await MergeAsync(held, role, ct);
            }

            return result;
        }

        return null;
    }

    /// <summary>One round: reads every shared role from every other hub.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var roles = state().ValidNodes().SelectMany(n => n.RolesAllowed).Where(r => r != HubLeaseLoop.Role).Distinct(StringComparer.Ordinal).ToList();
        var others = links.Targets().Where(t => t.Hub != links.Self).ToList();
        foreach (var gone in reachable.Keys.Where(h => others.All(t => t.Hub != h)))
        {
            reachable.TryRemove(gone, out _);
        }

        await Task.WhenAll(others.Select(t => ReadAsync(t.Hub, t.Conns, roles, ct)));
        ready = true;
    }

    /// <summary>Refreshes every interval until ct is cancelled; a failed round is logged and tried again.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log("role leases: reading the other hubs failed: " + e.Message);
            }

            try
            {
                await Task.Delay(Interval, clock, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private static PutResult Retry(string why) => new() { Ok = false, Reason = why + "; try again" };

    private static byte[] Request(string role) => new LeaseGet { Role = role }.ToByteArray();

    private static PutResult? Parse(byte[] reply)
    {
        try
        {
            return PutResult.Parser.ParseFrom(reply);
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }
    }

    private async Task ReadAsync(string hub, List<INatsConnection> conns, List<string> roles, CancellationToken ct)
    {
        // A hub counts as reachable only once its leases are read: it may hold newer ones than this hub.
        foreach (var role in roles.DefaultIfEmpty(HubLeaseLoop.Role))
        {
            if (await links.RequestAsync(conns, HubApi.LeaseGet(scope), Request(role), ct) is not { } reply)
            {
                if (reachable.TryRemove(hub, out _))
                {
                    log($"role leases: {hub} does not answer; deciding without it");
                }

                return;
            }

            if (role != HubLeaseLoop.Role)
            {
                await MergeAsync(reply, role, ct);
            }
        }

        reachable[hub] = true;
    }

    private async Task MergeAsync(byte[] reply, string role, CancellationToken ct)
    {
        if (reply.Length == 0)
        {
            return;
        }

        try
        {
            var record = SignedRecord.Parser.ParseFrom(reply);
            if (LeaseRecord.Parser.ParseFrom(record.Record).Role == role)
            {
                await merge(record, ct);
            }
        }
        catch (InvalidProtocolBufferException)
        {
            // A reply is not trusted; what does not decode is no lease.
        }
    }

    // Asks over all of a hub's URLs at once and takes the first answer: a dead URL must not use up the time.
    private async Task<T?> FirstAnswerAsync<T>(List<INatsConnection> conns, string subject, byte[] data, Func<byte[], T?> read, CancellationToken ct)
        where T : class
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(ForwardTimeout);
        var headers = new NatsHeaders { [ForwardedHeader] = links.Self };
        var asks = conns.Select(c => AskAsync(c, subject, data, headers, stop.Token)).ToList();
        while (asks.Count > 0)
        {
            var done = await Task.WhenAny(asks);
            asks.Remove(done);
            if (await done is { } reply && read(reply) is { } answer)
            {
                await stop.CancelAsync();
                return answer;
            }
        }

        ct.ThrowIfCancellationRequested();
        return null;
    }

    private async Task<byte[]?> AskAsync(INatsConnection conn, string subject, byte[] data, NatsHeaders headers, CancellationToken ct)
    {
        try
        {
            return await links.RequestAsync([conn], subject, data, ct, ForwardTimeout, headers);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
