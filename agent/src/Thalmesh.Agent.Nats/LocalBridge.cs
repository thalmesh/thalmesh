using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Send;
using Thalmesh.Messaging;
using Thalmesh.Messaging.V1;
using Proto = Thalmesh.Messaging.Local.V1;

namespace Thalmesh.Agent.Nats;

/// <summary>
/// Serves local clients on the LOCAL account (contracts 2.1, 2.2): send requests on local.v1.out.{scope}.{kind}
/// answered with a SendResult after the OUTBOX write, and the local.v1.ctl envelope, roster and status queries.
/// It answers only reply subjects that start with _INBOX_; any other request is dropped and counted, so no answer of
/// the agent can be steered into a stream. Each subscription is kept alive by the supervisor.
/// </summary>
public sealed class LocalBridge(INatsConnection local, SendService send, OutboxSender outbox, IRosters rosters, Func<Proto.AgentStatus> status, LoopSupervisor supervisor, IAgentLog log)
{
    /// <summary>The request header that makes a send idempotent.</summary>
    public const string IdempotencyHeader = "Thalmesh-Idempotency-Key";

    private long refused;

    /// <summary>Requests dropped because their reply subject was not an _INBOX_ subject.</summary>
    public long Refused => Interlocked.Read(ref refused);

    /// <summary>Serves every subject until cancelled, and each extra handler on its own subject.</summary>
    public Task RunAsync(CancellationToken ct, IReadOnlyList<LocalHandler>? extra = null) => Task.WhenAll(
        new[]
        {
            supervisor.KeepAsync("bridge send", t => ServeAsync("local.v1.out.>", SendAsync, t), ct),
            supervisor.KeepAsync("bridge envelope", t => ServeAsync(Subjects.LocalCtlEnvelopeGet, EnvelopeAsync, t), ct),
            supervisor.KeepAsync("bridge roster", t => ServeAsync(Subjects.LocalCtlRosterGet, RosterAsync, t), ct),
            supervisor.KeepAsync("bridge status", t => ServeAsync(Subjects.LocalCtlStatus, (_, _) => Task.FromResult<IMessage>(status()), t), ct),
        }.Concat((extra ?? []).Select(h => supervisor.KeepAsync("bridge " + h.Subject, t => ServeRawAsync(h, t), ct))));

    // An extra handler answers only reply subjects under its prefix; every other request is dropped and counted. With
    // the inbox prefix of one client, only that client can read the answer. The reply check also guards the permissions:
    // a client may make the server deliver LOCAL_IN messages to any subject, past its own publish permissions, but
    // those never carry an _INBOX_ reply subject.
    private async Task ServeRawAsync(LocalHandler handler, CancellationToken ct)
    {
        if (handler.Ready is not null)
        {
            await handler.Ready(ct);
        }

        await foreach (var msg in local.SubscribeAsync<byte[]>(handler.Subject, cancellationToken: ct))
        {
            if (msg.ReplyTo is null || !msg.ReplyTo.StartsWith(handler.ReplyPrefix, StringComparison.Ordinal))
            {
                Interlocked.Increment(ref refused);
                log.Refused("request on " + msg.Subject + " with a reply subject outside " + handler.ReplyPrefix);
                continue;
            }

            byte[] reply;
            try
            {
                reply = await handler.Handle(msg.Data ?? [], ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LoopFailed("bridge request " + msg.Subject, e, TimeSpan.Zero);
                continue;
            }

            await msg.ReplyAsync(reply, cancellationToken: ct);
        }
    }

    private async Task ServeAsync(string subject, Func<NatsMsg<byte[]>, CancellationToken, Task<IMessage>> handle, CancellationToken ct)
    {
        await foreach (var msg in local.SubscribeAsync<byte[]>(subject, cancellationToken: ct))
        {
            if (msg.ReplyTo is null || !msg.ReplyTo.StartsWith("_INBOX_", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref refused);
                log.Refused("request on " + msg.Subject + " with a reply subject outside _INBOX_");
                continue;
            }

            IMessage reply;
            try
            {
                reply = await handle(msg, ct);
            }
            catch (InvalidProtocolBufferException)
            {
                reply = LocalProto.ToProto(SendReply.Reject("malformed request"));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                // No answer: the client sees a timeout and sends again with its idempotency key.
                log.LoopFailed("bridge request " + msg.Subject, e, TimeSpan.Zero);
                continue;
            }

            await msg.ReplyAsync(reply.ToByteArray(), cancellationToken: ct);
        }
    }

    private async Task<IMessage> SendAsync(NatsMsg<byte[]> msg, CancellationToken ct)
    {
        // local.v1.out.{scope}.{kind}: the kind is dotted, so it is everything after the scope token.
        var tokens = msg.Subject.Split('.', 5);
        if (tokens.Length != 5)
        {
            return LocalProto.ToProto(SendReply.Reject("bad subject"));
        }

        var body = Body.Parser.ParseFrom(msg.Data ?? []);
        string? key = null;
        if (msg.Headers?.TryGetValue(IdempotencyHeader, out var values) == true)
        {
            key = values.ToString();
        }

        return LocalProto.ToProto(await send.SendAsync(new SendRequest(tokens[3], tokens[4], body, key), ct));
    }

    private async Task<IMessage> EnvelopeAsync(NatsMsg<byte[]> msg, CancellationToken ct)
    {
        var query = Proto.EnvelopeQuery.Parser.ParseFrom(msg.Data ?? []);
        var state = await outbox.StateAsync(query.Scope, Convert.ToHexStringLower(query.EnvelopeId.Span), ct);
        return LocalProto.ToProto(state);
    }

    private Task<IMessage> RosterAsync(NatsMsg<byte[]> msg, CancellationToken ct)
    {
        var query = Proto.RosterQuery.Parser.ParseFrom(msg.Data ?? []);
        var roster = rosters.For(query.Scope);
        return Task.FromResult<IMessage>(roster is null ? new Proto.RosterView { Scope = query.Scope } : LocalProto.ToProto(roster));
    }
}
