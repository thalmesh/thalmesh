using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Hub.Lease;
using Thalmesh.Hub.Tests.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Lease;

/// <summary>
/// The lease signer as the local user hub on a node server with the agent's rendered LOCAL permissions, against a
/// stand-in agent that answers like the real one or deliberately wrong.
/// </summary>
public sealed class LeaseSignerTests
{
    private const string Scope = "scope-t";
    private const string Node = "hub-p";

    private enum Answer
    {
        Good,
        WrongEpoch,
        Unsigned,
        OtherKey,
        OldRenewal,
    }

    [Fact]
    public async Task TheSignerReachesTheAgentAsUserHubAndChecksEveryAnswer()
    {
        await using var server = await AgentLocalServer.StartAsync();
        var roster = new TestRoster(Scope);
        var identity = new TestSigner();
        var other = new TestSigner();
        var answer = Answer.Good;
        await using var agent = new NatsConnection(server.Agent.Opts(server.Url));
        await agent.ConnectAsync();
        var serving = await Serve(agent, () => answer, identity, other);

        await using var local = new NatsConnection(server.Hub.Opts(server.Url, LocalAgentLeaseSigner.InboxPrefix));
        var signer = new LocalAgentLeaseSigner(local, Scope, Node, () => identity.Point, roster.Verifier(), TimeProvider.System);
        var ok = await signer.SignAsync("hub", 3);
        Assert.Equal(3UL, LeaseRecord.Parser.ParseFrom(ok.Record).Epoch);

        foreach (var wrong in new[] { Answer.WrongEpoch, Answer.Unsigned, Answer.OtherKey, Answer.OldRenewal })
        {
            answer = wrong;
            await Assert.ThrowsAsync<InvalidOperationException>(() => signer.SignAsync("hub", 3));
        }

        Assert.False(serving.IsFaulted);
    }

    [Fact]
    public async Task WithTheDefaultReplyPrefixUserHubGetsNoAnswer()
    {
        // The node server lets user hub subscribe only to _INBOX_hub.>: the client default _INBOX. never gets a reply.
        await using var server = await AgentLocalServer.StartAsync();
        var identity = new TestSigner();
        await using var agent = new NatsConnection(server.Agent.Opts(server.Url));
        await agent.ConnectAsync();
        _ = await Serve(agent, () => Answer.Good, identity, identity);
        await using var local = new NatsConnection(server.Hub.Opts(server.Url));
        var signer = new LocalAgentLeaseSigner(local, Scope, Node, () => identity.Point, new TestRoster(Scope).Verifier(), TimeProvider.System);
        var e = await Assert.ThrowsAnyAsync<Exception>(() => signer.SignAsync("hub", 3));
        Assert.True(e is NatsException or TimeoutException, e.ToString());
    }

    // Subscribes before returning (so no request races the subscription), then answers in the background.
    private static async Task<Task> Serve(NatsConnection agent, Func<Answer> answer, TestSigner identity, TestSigner other)
    {
        var sub = await agent.SubscribeCoreAsync<byte[]>(LocalAgentLeaseSigner.Subject);
        await agent.PingAsync();
        return Task.Run(async () =>
        {
            await foreach (var msg in sub.Msgs.ReadAllAsync())
            {
                var a = answer();
                var asked = LeaseRecord.Parser.ParseFrom(msg.Data);
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var lease = new LeaseRecord(asked)
                {
                    Epoch = a == Answer.WrongEpoch ? asked.Epoch + 1 : asked.Epoch,
                    RenewedAtUnixMs = a == Answer.OldRenewal ? now - (long)TimeSpan.FromMinutes(5).TotalMilliseconds : now,
                };
                var signed = a switch
                {
                    Answer.Unsigned => new SignedRecord { Type = RecordType.Lease, Record = lease.ToByteString() },
                    Answer.OtherKey => other.Sign(RecordType.Lease, lease),
                    _ => identity.Sign(RecordType.Lease, lease),
                };
                await msg.ReplyAsync(signed.ToByteArray());
            }
        });
    }
}
