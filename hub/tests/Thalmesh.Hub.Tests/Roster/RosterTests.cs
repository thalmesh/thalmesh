using System.Text;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Tests.Roster;

/// <summary>Roster snapshots and hub settings as read from JSON.</summary>
public sealed class RosterTests
{
    [Fact]
    public void ReadsSnapshotsAndSettings()
    {
        var a = TestData.Roster("scope-a");
        Assert.Equal(3, a.Nodes.Count);
        Assert.Empty(a.Node("app-1")!.Roles);
        Assert.Equal(["hub", "assistant"], a.Node("node-b")!.Roles);
        var s = TestData.Settings();
        Assert.NotNull(s.WebSocket);
        Assert.True(s.Scopes[1].Limits.IsEmpty);
    }

    [Fact]
    public void HubIndexSkipsHubsThatAreNotValidNodes()
    {
        var b = TestData.Roster("scope-b");
        Assert.Equal(0, b.HubIndex("node-x"));
        Assert.Equal(1, b.HubIndex("node-a"));
        Assert.Equal(-1, b.HubIndex("node-gone"));
    }

    [Theory]
    [InlineData("UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN", true)]
    [InlineData("UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMM", false)] // CRC broken
    [InlineData("AB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RMN", false)] // not a user key
    [InlineData("UB6GI4QNE5ZNU7LM2RXMPIXXCEZRSXAMDDAZWYM46CCTUX6QGVEK2RM", false)] // short
    [InlineData("", false)]
    public void ChecksUserNKeys(string key, bool valid)
    {
        Assert.Equal(valid, NKeys.IsUserPublicKey(key));
    }

    [Fact]
    public void RejectsUnknownFields()
    {
        var json = """{ "scope": "scope-a", "nodes": [], "hubs": [], "extra": 1 }""";
        Assert.Throws<InvalidDataException>(() => FileRosterSource.Decode(Encoding.UTF8.GetBytes(json)));
        Assert.Throws<InvalidDataException>(() =>
            HubSettingsJson.Decode(Encoding.UTF8.GetBytes("""{ "server_name": "x", "bogus": true }""")));
    }

    [Fact]
    public void RejectsTheReservedScope()
    {
        var json = """{ "scope": "local", "nodes": [], "hubs": [] }""";
        Assert.Throws<InvalidDataException>(() => FileRosterSource.Decode(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public async Task FileSourceChecksTheScopeItHolds()
    {
        var src = new FileRosterSource(new Dictionary<string, string> { ["scope-b"] = TestData.File("roster-scope-a.json") });
        await Assert.ThrowsAsync<InvalidDataException>(() => src.SnapshotAsync("scope-b"));
        await Assert.ThrowsAsync<InvalidDataException>(() => src.SnapshotAsync("scope-c"));
    }
}
