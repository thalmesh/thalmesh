using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// The hub API's puts of leases that the hubs share (every role but their own). Each may wait for another hub, so they
/// run beside the serve loop: they must not hold up the hub role's own puts, nor another hub's put that this hub has
/// to answer.
/// </summary>
internal sealed class SharedLeasePuts(string scope, INatsConnection conn, RosterStore roster, LeaseStore lease, IRecordVerifier verifier, Action<string> log)
{
    /// <summary>Most puts handled at once; one more is refused, never queued.</summary>
    public const int MaxAtOnce = 16;

    private readonly SemaphoreSlim room = new(MaxAtOnce, MaxAtOnce);

    /// <summary>The other hubs' part; null when this hub decides alone.</summary>
    public RoleLeaseShare? Share { get; set; }

    /// <summary>True for a put that belongs here.</summary>
    public bool Takes(NatsMsg<byte[]> msg)
    {
        if (Share is null || msg.Subject != HubApi.LeasePut(scope))
        {
            return false;
        }

        try
        {
            return IsShared(SignedRecord.Parser.ParseFrom(msg.Data ?? []));
        }
        catch (InvalidProtocolBufferException)
        {
            return false;
        }
    }

    /// <summary>Starts answering a put and returns; answer does the work and never runs more than <see cref="MaxAtOnce"/> times at once.</summary>
    public async Task StartAsync(NatsMsg<byte[]> msg, Func<Task> answer, CancellationToken ct)
    {
        if (room.Wait(0, ct))
        {
            _ = RunAsync(msg.Subject, answer, ct);
        }
        else if (msg.ReplyTo is { } reply && reply.StartsWith("_INBOX_", StringComparison.Ordinal))
        {
            await conn.PublishAsync(reply, Refused("too many lease puts at once; try again").ToByteArray(), cancellationToken: ct);
        }
    }

    /// <summary>
    /// The answer to a put that this hub does not decide, or null when it decides. This hub's own checks come first: it
    /// passes no junk on, and a lease that it could not take over itself would block the role for a holder that is
    /// told no.
    /// </summary>
    public async Task<PutResult?> DecideElsewhereAsync(SignedRecord record, bool forwarded, CancellationToken ct)
    {
        if (Share is not { } share || !IsShared(record))
        {
            return null;
        }

        var (l, refusal) = lease.Check(scope, record, await roster.StateAsync(ct), verifier);
        if (l is null)
        {
            return Refused(refusal);
        }

        if (await share.DecideElsewhereAsync(record, l.Role, forwarded, ct) is not { } decided)
        {
            return null;
        }

        var here = decided.Ok && await lease.GetAsync(l.Role, ct) is { } s ? LeaseRecord.Parser.ParseFrom(s.Record.Record) : null;
        return !decided.Ok || (here?.HolderNode == l.HolderNode && here.Epoch >= l.Epoch && here.RenewedAtUnixMs >= l.RenewedAtUnixMs)
            ? decided
            : Refused("accepted by the deciding hub, but this hub could not take the lease over; try again");
    }

    private static PutResult Refused(string reason) => new() { Ok = false, Reason = reason };

    // Not the hubs' own role, and not a record that the store refuses anyway.
    private static bool IsShared(SignedRecord record)
    {
        try
        {
            return record.Type == RecordType.Lease && LeaseRecord.Parser.ParseFrom(record.Record).Role != HubLeaseLoop.Role;
        }
        catch (InvalidProtocolBufferException)
        {
            return false;
        }
    }

    private async Task RunAsync(string subject, Func<Task> answer, CancellationToken ct)
    {
        try
        {
            await answer();
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
            {
                log($"hub API {subject} failed: {e.Message}");
            }
        }
        finally
        {
            room.Release();
        }
    }
}
