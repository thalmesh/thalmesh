using Thalmesh.Identity.Pairing;
using Thalmesh.Identity.Roster;

namespace Thalmesh.Identity.Tests;

public class TokenTests
{
    [Theory]
    [InlineData("node-a", true)]
    [InlineData("a", true)]
    [InlineData("-a", false)]
    [InlineData("Node", false)]
    [InlineData("", false)]
    [InlineData("a-a-a-a-a-a-a-a-a-a-a-a-a-a-a-a-a", false)]
    public void NodeIdsFollowTheTokenRule(string value, bool valid)
    {
        Assert.Equal(valid, TokenRules.IsValidNodeId(value));
    }

    [Fact]
    public void ScopeLocalIsReserved()
    {
        Assert.False(TokenRules.IsValidScope("local"));
        Assert.True(TokenRules.IsValidScope("scope-a"));
    }

    [Fact]
    public void NewMailboxIdsAreValidAndDistinct()
    {
        var ids = Enumerable.Range(0, 50).Select(_ => MailboxId.New()).ToList();
        Assert.All(ids, id => Assert.True(TokenRules.IsValidMailbox(id) && id.Length == MailboxId.Length));
        Assert.Equal(50, ids.Distinct().Count());
    }
}
