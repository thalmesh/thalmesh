using System.Collections.Concurrent;
using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Agent.Nats;
using Thalmesh.Messaging;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>Serves lease.get and lease.put of scope-a on a hub server like the hub service, without its rules.</summary>
internal sealed class HubLeaseResponder : IAsyncDisposable
{
    private readonly NatsConnection connection;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, byte[]> stored = new();
    private readonly List<Task> loops = [];

    private HubLeaseResponder(NatsConnection connection) => this.connection = connection;

    public static async Task<HubLeaseResponder> StartAsync(string url)
    {
        var responder = new HubLeaseResponder(new NatsConnection(new NatsOpts
        {
            Url = url,
            AuthOpts = new NatsAuthOpts { Username = "hubsvc", Password = "hubsvc" },
            SerializerRegistry = RawRegistry.Instance,
        }));
        await responder.ServeAsync(Subjects.HubLeaseGet("scope-a"), data =>
            responder.stored.GetValueOrDefault(LeaseGet.Parser.ParseFrom(data).Role, []));
        await responder.ServeAsync(Subjects.HubLeasePut("scope-a"), data =>
        {
            var lease = LeaseRecord.Parser.ParseFrom(SignedRecord.Parser.ParseFrom(data).Record);
            responder.stored[lease.Role] = data;
            return new PutResult { Ok = true }.ToByteArray();
        });
        await responder.connection.PingAsync();
        return responder;
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await connection.DisposeAsync();
        try
        {
            await Task.WhenAll(loops);
        }
        catch (OperationCanceledException)
        {
            // stopped
        }

        stop.Dispose();
    }

    private async Task ServeAsync(string subject, Func<byte[], byte[]> handle)
    {
        var sub = await connection.SubscribeCoreAsync<byte[]>(subject, cancellationToken: stop.Token);
        loops.Add(Task.Run(async () =>
        {
            await foreach (var msg in sub.Msgs.ReadAllAsync(stop.Token))
            {
                await msg.ReplyAsync(handle(msg.Data ?? []), cancellationToken: stop.Token);
            }
        }));
    }
}
