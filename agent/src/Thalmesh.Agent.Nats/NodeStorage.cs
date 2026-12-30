using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Thalmesh.Agent.Nats;

/// <summary>
/// The agent's buckets on the node server's AGENT account, out of reach of local clients (contracts 2.1, 3.4), and
/// the LOCAL_IN stream on its LOCAL account (2.3).
/// </summary>
public sealed record NodeStorage(NatsKvBucket Outbox, NatsKvBucket OutboxSeq, NatsKvBucket OutboxIdem, NatsKvBucket Inbox, NatsKvBucket Lanes)
{
    /// <summary>Seen window of INBOX and LANES: the 8-day epoch-key life plus a day.</summary>
    public static readonly TimeSpan SeenWindow = TimeSpan.FromDays(9);

    /// <summary>Byte limit of a ROSTER_&lt;scope&gt; copy, like the hub's (contracts 3.3).</summary>
    public const long RosterMaxBytes = 256L * 1024 * 1024;

    /// <summary>The copy of a scope's roster, ROSTER_&lt;scope&gt; in AGENT (contracts 1.5); keys are never aged out.</summary>
    public static Task<NatsKvBucket> OpenRosterAsync(INatsJSContext agent, string scope, CancellationToken ct = default) =>
        NatsKvBucket.OpenAsync(agent, "ROSTER_" + scope, null, RosterMaxBytes, ct);

    /// <summary>The highest role leases this node has seen, LEASES in AGENT (contracts 2.4).</summary>
    public static Task<NatsKvBucket> OpenLeasesAsync(INatsJSContext agent, CancellationToken ct = default) =>
        NatsKvBucket.OpenAsync(agent, "LEASES", null, ct);

    /// <summary>Creates or opens everything, idempotently.</summary>
    public static async Task<NodeStorage> OpenAsync(INatsJSContext agent, INatsJSContext local, CancellationToken ct = default)
    {
        await local.CreateOrUpdateStreamAsync(
            new StreamConfig("LOCAL_IN", ["local.v1.in.>"])
            {
                Storage = StreamConfigStorage.File,
                MaxAge = TimeSpan.FromDays(7),
                DuplicateWindow = TimeSpan.FromMinutes(10),
            },
            ct);
        return new NodeStorage(
            await NatsKvBucket.OpenAsync(agent, "OUTBOX", null, ct),
            await NatsKvBucket.OpenAsync(agent, "OUTBOX_SEQ", null, ct),
            await NatsKvBucket.OpenAsync(agent, "OUTBOX_IDEM", TimeSpan.FromDays(7), ct),
            await NatsKvBucket.OpenAsync(agent, "INBOX", SeenWindow, ct),
            await NatsKvBucket.OpenAsync(agent, "LANES", SeenWindow, ct));
    }
}
