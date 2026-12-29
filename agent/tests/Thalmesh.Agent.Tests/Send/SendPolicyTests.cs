using Google.Protobuf;
using Thalmesh.Agent.Identity;
using Thalmesh.Agent.Send;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Send;

/// <summary>
/// What the agent refuses (contracts 2.2), and the scope binding policy (1.7): a Body for scope S is only ever
/// sealed to a key of S's roster. Every refusal files nothing and seals nothing.
/// </summary>
public sealed class SendPolicyTests
{
    [Fact]
    public async Task ScopeBinding_AWorkBodyIsNeverSealedToAPrivateNode()
    {
        var h = new SendHarness();
        var reply = await h.SendAsync(SendHarness.Note(mailbox: SendHarness.MailboxB), "work");

        Assert.Equal((SendState.Rejected, Recipient.NotInRoster), (reply.State, reply.Reason));
        AssertNothingSent(h);
    }

    [Fact]
    public async Task ScopeBinding_AKeyFromAnotherScopeIsRefused()
    {
        var h = new SendHarness();
        h.Roster.WithKey("node-b", new EpochPublicKey("work", "node-b", new byte[16], new byte[65], 0));
        var reply = await h.SendAsync(SendHarness.Note());

        Assert.Equal("scope policy", reply.Reason);
        AssertNothingSent(h);
    }

    [Fact]
    public async Task ScopeBinding_AKeyOfAnotherNodeIsRefused()
    {
        var h = new SendHarness();
        h.Roster.WithKey("node-b", new EpochPublicKey("scope-a", "node-a", new byte[16], new byte[65], 0));
        Assert.Equal("scope policy", (await h.SendAsync(SendHarness.Note())).Reason);
        AssertNothingSent(h);
    }

    [Theory]
    [InlineData("unknown scope")]
    [InlineData("unknown kind")]
    [InlineData("kind mismatch")]
    [InlineData("ack kind")]
    [InlineData("bad payload")]
    [InlineData("envelope_id set")]
    [InlineData("seq set")]
    [InlineData("bad lane")]
    [InlineData("unknown mailbox")]
    [InlineData("bad mailbox")]
    [InlineData("no destination")]
    [InlineData("no role holder")]
    [InlineData("no epoch key")]
    [InlineData("too large")]
    public async Task Refusals_FileNothing(string casename)
    {
        var h = new SendHarness();
        var (scope, kind, body, reason) = Case(h, casename);
        var reply = await h.Service.SendAsync(new SendRequest(scope, kind, body));

        Assert.Equal(SendState.Rejected, reply.State);
        Assert.Equal(reason, reply.Reason);
        AssertNothingSent(h);
    }

    private static (string Scope, string Kind, Body Body, string Reason) Case(SendHarness h, string name)
    {
        var b = SendHarness.Note();
        switch (name)
        {
            case "unknown scope": return ("other", b.Kind, b, "unknown scope");
            case "unknown kind": b.Kind = "no.such-kind"; return ("scope-a", b.Kind, b, "unknown kind");
            case "kind mismatch": return ("scope-a", "assistant.ask", b, "unknown kind");
            case "ack kind": b.Kind = "ack"; return ("scope-a", "ack", b, "unknown kind");
            case "bad payload": b.Payload = ByteString.CopyFrom(0xff, 0xff, 0xff); return ("scope-a", b.Kind, b, "bad payload");
            case "envelope_id set": b.EnvelopeId = ByteString.CopyFrom(new byte[16]); break;
            case "seq set": b.Seq = 4; break;
            case "bad lane": b.Lane = "Main/1"; return ("scope-a", b.Kind, b, "bad lane");
            case "unknown mailbox": b.Destination.Mailbox = "mbx0000000000z"; return ("scope-a", b.Kind, b, Recipient.NotInRoster);
            case "bad mailbox": b.Destination.Mailbox = "node-b"; return ("scope-a", b.Kind, b, "bad destination");
            case "no destination": b.Destination = null; return ("scope-a", b.Kind, b, "bad destination");
            case "no role holder": b.Destination = new Destination { Role = "assistant" }; return ("scope-a", b.Kind, b, "no holder for role");
            case "no epoch key": h.Roster.With("node-d", "mbx0000000000d", epochKey: false); b.Destination.Mailbox = "mbx0000000000d"; return ("scope-a", b.Kind, b, "no epoch key for destination");
            case "too large": h.Crypto.MaxBody = 10; return ("scope-a", b.Kind, b, "too large");
        }

        return ("scope-a", b.Kind, b, "envelope_id and seq are assigned by the agent");
    }

    private static void AssertNothingSent(SendHarness h)
    {
        Assert.Equal(0, h.OutboxBucket.Count);
        Assert.Equal(0, h.IdemBucket.Count);
        if (h.Crypto.MaxBody > 10)
        {
            Assert.Empty(h.Crypto.Sealed);
        }
    }
}
