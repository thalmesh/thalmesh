using Google.Protobuf;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>The lookups a state keeps over its stored records.</summary>
public sealed class RosterIndexTests
{
    [Fact]
    public void AnAddToACloneLeavesTheOriginalAsItWas()
    {
        var key = ByteString.CopyFrom(new TestSigner().KeyId);
        var signed = new SignedRecord { Signature = new Signature { KeyId = ByteString.CopyFrom(new TestSigner().KeyId) } };
        var index = new RosterIndex();
        index.AddNode(new NodeRecord { KeyId = key, NodeId = "node-a" }, signed);
        var clone = index.Clone();
        clone.AddNode(new NodeRecord { KeyId = key, NodeId = "node-b" }, signed);
        Assert.Equal(["node-a", "node-b"], clone.Carriers(RosterState.Hex(key)).Select(n => n.NodeId));
        Assert.Equal(["node-a"], index.Carriers(RosterState.Hex(key)).Select(n => n.NodeId));
    }
}
