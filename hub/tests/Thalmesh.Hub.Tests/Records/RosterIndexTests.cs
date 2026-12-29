using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>The index's field check (V4) against a plain scan of the NodeRecords that carry the revoked key.</summary>
public sealed class RosterIndexTests
{
    private static readonly string[] NodeIds = ["", "node-a", "node-b"];
    private static readonly string[] Mailboxes = ["", "mb-a", "mb-b"];
    private static readonly string[] Users = ["", "UA", "UB"];

    [Fact]
    public void FieldsMatchDecidesAsAScanOfTheCarriers()
    {
        var key = ByteString.CopyFrom(new TestSigner().KeyId);
        var carriers = new List<NodeRecord>
        {
            new() { KeyId = key, NodeId = "node-a", Mailbox = "mb-a", NatsUser = "UA" },
            new() { KeyId = key, NodeId = "node-b", Mailbox = "mb-a", NatsUser = "" },
        };
        var index = new RosterIndex();
        var signed = new SignedRecord { Signature = new Signature { KeyId = ByteString.CopyFrom(new TestSigner().KeyId) } };
        Assert.True(index.FieldsMatch(new RevocationRecord { KeyId = key, NodeId = "node-x" })); // no carrier yet
        foreach (var n in carriers)
        {
            index.AddNode(n, signed);
        }

        var cases = 0;
        foreach (var id in NodeIds)
        {
            foreach (var mb in Mailboxes)
            {
                foreach (var user in Users)
                {
                    var r = new RevocationRecord { KeyId = key, NodeId = id, Mailbox = mb, NatsUser = user };
                    Assert.Equal(Scan(carriers, r), index.FieldsMatch(r));
                    cases++;
                }
            }
        }

        Assert.Equal(27, cases);
        Assert.True(index.FieldsMatch(new RevocationRecord { KeyId = key, NodeId = "node-b", Mailbox = "mb-a" }));
        Assert.False(index.FieldsMatch(new RevocationRecord { KeyId = key, NodeId = "node-b", NatsUser = "UA" }));
    }

    [Fact]
    public void AnAddToACloneLeavesTheOriginalAsItWas()
    {
        var key = ByteString.CopyFrom(new TestSigner().KeyId);
        var signed = new SignedRecord { Signature = new Signature { KeyId = ByteString.CopyFrom(new TestSigner().KeyId) } };
        var index = new RosterIndex();
        index.AddNode(new NodeRecord { KeyId = key, NodeId = "node-a" }, signed);
        var clone = index.Clone();
        clone.AddNode(new NodeRecord { KeyId = key, NodeId = "node-b" }, signed);
        var b = new RevocationRecord { KeyId = key, NodeId = "node-b" };
        Assert.True(clone.FieldsMatch(b));
        Assert.False(index.FieldsMatch(b));
    }

    // The rule as the carriers scan put it before the index kept projections.
    private static bool Scan(List<NodeRecord> carriers, RevocationRecord r) => carriers.Any(n =>
        (r.NodeId.Length == 0 || r.NodeId == n.NodeId)
        && (r.Mailbox.Length == 0 || r.Mailbox == n.Mailbox)
        && (r.NatsUser.Length == 0 || r.NatsUser == n.NatsUser));
}
