using System.Collections.Concurrent;
using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Agent.Crypto;
using Thalmesh.Agent.Nats;
using Thalmesh.Agent.Storage;
using Thalmesh.Agent.Tests.Crypto;
using Thalmesh.Messaging.App.V1;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// The roster loops against a stand-in hub service on a real hub server (contracts 3.3): the agent fills its
/// roster copy from roster.get, publishes its epoch key with roster.put, and a new epoch key of node-b on
/// roster.watch is node-b's sign of life, so the unacked note to node-b goes out again at once.
/// </summary>
[Collection("nats-servers")]
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RosterSyncEndToEndTests
{
    private const string MailboxA = "mbx0000000000a";
    private const string MailboxB = "mbx0000000000b";

    [Fact]
    public async Task TheAgentFollowsTheHubRosterAndANewEpochKeyKicksItsOutbox()
    {
        var mailboxes = new Dictionary<string, string> { ["node-a"] = MailboxA, ["node-b"] = MailboxB };
        using var scope = new RealScope(mailboxes, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await using var mesh = await MeshTopology.StartAsync(mailboxes);
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var hub = await FakeHubService.StartAsync(mesh.Hub.Url, scope.Records, cts.Token);

        var copy = new RosterCopy(
            new Dictionary<string, Thalmesh.Identity.Roster.RootKey> { [RealScope.Scope] = scope.Root },
            new Dictionary<string, IKvBucket> { [RealScope.Scope] = new MemoryKvBucket("ROSTER_scope-a") },
            TimeProvider.System);
        var rosters = new IdentityRosters([new RosterScope(scope.Root, "node-a")], copy, TimeProvider.System);
        var keys = ScopeKeys.Load(scope.StateDir("node-a"), RealScope.Scope);
        var scopeConnection = await mesh.ConnectAsync("node-a", "scope", "_INBOX_" + MailboxA);
        var runtime = await AgentRuntime.CreateAsync(
            new AgentConnections(await mesh.ConnectAsync("node-a", "agentstate"), await mesh.ConnectAsync("node-a", "agent"), new Dictionary<string, INatsConnection> { [RealScope.Scope] = scopeConnection }),
            rosters,
            new IdentityEnvelopeCrypto(rosters, new Dictionary<string, ScopeKeys> { [RealScope.Scope] = keys }),
            TimeProvider.System,
            new AgentRuntimeOptions { Scopes = [RealScope.Scope], PassEvery = TimeSpan.FromMilliseconds(200) },
            new StderrAgentLog(),
            cts.Token);
        IdentityLoops.Attach(runtime, RealScope.Scope, "node-a", scopeConnection, copy, rosters, keys, TimeProvider.System);
        _ = Task.Run(() => runtime.RunAsync(cts.Token), cts.Token);

        await Until(() => rosters.For(RealScope.Scope)?.Node("node-b") is not null, "node-b in the roster from roster.get");
        await Until(() => hub.Puts.Any(r => r.Type == RecordType.EpochKey), "node-a's epoch key put to the hub");

        var host = await mesh.ConnectAsync("node-a", "host", "_INBOX_host");
        var body = new Body { Kind = "assistant.note", Lane = "main", Destination = new Destination { Mailbox = MailboxB }, Payload = new AssistantNote { Text = "x" }.ToByteString() };
        await host.RequestAsync<byte[], byte[]>("local.v1.out.scope-a.assistant.note", body.ToByteArray());
        await Until(() => runtime.Outbox.StatusAsync().Result.AwaitingAck == 1, "the note published");

        await hub.PublishWatchAsync(scope.NewEpochRecord("node-b", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        await Until(() => runtime.Outbox.StatusAsync().Result.Counters.Resent >= 1, "a resend kicked by node-b's new epoch key");
        await cts.CancelAsync();
    }

    private static async Task Until(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("waited for " + what);
            }

            await Task.Delay(100);
        }
    }

    /// <summary>A stand-in for step 5's hub service: roster.get pages, roster.put stores and publishes on watch.</summary>
    private sealed class FakeHubService(NatsConnection connection, List<SignedRecord> records)
    {
        public ConcurrentQueue<SignedRecord> Puts { get; } = new();

        public static async Task<FakeHubService> StartAsync(string url, IReadOnlyList<SignedRecord> records, CancellationToken ct)
        {
            var connection = new NatsConnection(NatsOpts.Default with { Url = url, AuthOpts = NatsAuthOpts.Default with { Username = "hubsvc", Password = "hubsvc" }, SerializerRegistry = RawRegistry.Instance });
            await connection.ConnectAsync();
            var service = new FakeHubService(connection, [.. records]);
            var get = await connection.SubscribeCoreAsync<byte[]>("scope-a.hub.roster.get", cancellationToken: ct);
            var put = await connection.SubscribeCoreAsync<byte[]>("scope-a.hub.roster.put", cancellationToken: ct);
            _ = Task.Run(() => service.ServeGetAsync(get, ct), ct);
            _ = Task.Run(() => service.ServePutAsync(put, ct), ct);
            await connection.PingAsync(ct);
            return service;
        }

        public Task PublishWatchAsync(SignedRecord record) =>
            connection.PublishAsync("scope-a.hub.roster.watch", record.ToByteArray()).AsTask();

        private async Task ServeGetAsync(INatsSub<byte[]> sub, CancellationToken ct)
        {
            await foreach (var msg in sub.Msgs.ReadAllAsync(ct))
            {
                var chunk = new RosterChunk { Revision = 1, More = false };
                lock (records)
                {
                    chunk.Records.AddRange(records);
                }

                await msg.ReplyAsync(chunk.ToByteArray(), cancellationToken: ct);
            }
        }

        private async Task ServePutAsync(INatsSub<byte[]> sub, CancellationToken ct)
        {
            await foreach (var msg in sub.Msgs.ReadAllAsync(ct))
            {
                var record = SignedRecord.Parser.ParseFrom(msg.Data);
                Puts.Enqueue(record);
                lock (records)
                {
                    records.Add(record);
                }

                await msg.ReplyAsync(new PutResult { Ok = true }.ToByteArray(), cancellationToken: ct);
                await PublishWatchAsync(record);
            }
        }
    }
}
