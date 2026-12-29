using System.Collections.Concurrent;
using NATS.Client.Core;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// Delivery phases seen on local.v1.evt.delivery, in order. The subscription is registered with the server before
/// SubscribeAsync returns, so no event published afterwards can be missed.
/// </summary>
internal sealed class EventLog
{
    private readonly ConcurrentQueue<Proto.EnvelopePhase> phases = new();

    public static async Task<EventLog> SubscribeAsync(NatsConnection connection, string subject, CancellationToken ct)
    {
        var log = new EventLog();
        var sub = await connection.SubscribeCoreAsync<byte[]>(subject, cancellationToken: ct);
        await connection.PingAsync(ct);
        _ = Task.Run(
            async () =>
            {
                await foreach (var msg in sub.Msgs.ReadAllAsync(ct))
                {
                    log.phases.Enqueue(Proto.EnvelopeState.Parser.ParseFrom(msg.Data).Phase);
                }
            },
            ct);
        return log;
    }

    public List<Proto.EnvelopePhase> Snapshot() => [.. phases];
}
