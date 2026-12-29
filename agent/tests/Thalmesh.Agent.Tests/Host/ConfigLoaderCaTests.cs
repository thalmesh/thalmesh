using Thalmesh.Agent.Host;

namespace Thalmesh.Agent.Tests.Host;

/// <summary>A scope's CA file: the config's own, else the one pairing wrote next to the scope file (ca_file).</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class ConfigLoaderCaTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("thalmesh-agent-test-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public async Task ScopesFromPairingFiles_TakeTheCaFileOfTheScopeFile()
    {
        WriteScopeFile("""  "ca_file": "scope-a.ca.pem",""");

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ""));

        Assert.Equal(Path.Combine(dir, "scopes", "scope-a.ca.pem"), Assert.Single(config.Scopes).CaFile);
    }

    [Fact]
    public async Task AScopeWithoutCaFileInTheConfig_FallsBackToTheScopeFile()
    {
        WriteScopeFile("""  "ca_file": "scope-a.ca.pem",""");

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: null)));

        Assert.Equal(Path.Combine(dir, "scopes", "scope-a.ca.pem"), Assert.Single(config.Scopes).CaFile);
    }

    [Fact]
    public async Task AnExplicitCaFileInTheConfig_WinsOverTheScopeFile()
    {
        WriteScopeFile("""  "ca_file": "scope-a.ca.pem",""");

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: "/etc/own-ca.pem")));

        Assert.Equal("/etc/own-ca.pem", Assert.Single(config.Scopes).CaFile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutAnyCaFile_TheCaFileStaysNull(bool scopeFileExists)
    {
        if (scopeFileExists)
        {
            WriteScopeFile(string.Empty);
        }

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: null)));

        Assert.Null(Assert.Single(config.Scopes).CaFile);
    }

    [Fact]
    public async Task ACaFileInTheScopeFile_IsRelativeToItsFolderOrAbsolute()
    {
        WriteScopeFile("""  "ca_file": "sub/ca.pem",""");
        var relative = await ConfigLoader.LoadAsync(WriteConfig(scopes: ""));
        Assert.Equal(Path.Combine(dir, "scopes", "sub", "ca.pem"), Assert.Single(relative.Scopes).CaFile);

        WriteScopeFile("""  "ca_file": "/etc/hub-ca.pem",""");
        var absolute = await ConfigLoader.LoadAsync(WriteConfig(scopes: ""));
        Assert.Equal("/etc/hub-ca.pem", Assert.Single(absolute.Scopes).CaFile);
    }

    [Fact]
    public async Task AnExplicitScopeWithTheSameRootKey_TakesTheCaFile()
    {
        WriteScopeFile("""  "ca_file": "scope-a.ca.pem",""");

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: null, root: Key('a'))));

        Assert.Equal(Path.Combine(dir, "scopes", "scope-a.ca.pem"), Assert.Single(config.Scopes).CaFile);
    }

    [Fact]
    public async Task AScopeFileOfOtherRights_IsIgnoredForAnExplicitScope()
    {
        WriteScopeFile("""  "ca_file": "scope-a.ca.pem",""", mode: (UnixFileMode)0b110_100_100);

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: null)));

        Assert.Null(Assert.Single(config.Scopes).CaFile);
    }

    [Fact]
    public async Task AScopeFileForAnotherNode_IsIgnoredForAnExplicitScope()
    {
        WriteScopeFile("""  "ca_file": "scope-a.ca.pem",""", node: "node-z");

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: null)));

        Assert.Null(Assert.Single(config.Scopes).CaFile);
    }

    [Fact]
    public async Task AScopeFileWithAnotherRootKey_IsIgnoredForAnExplicitScope()
    {
        WriteScopeFile("""  "ca_file": "scope-a.ca.pem",""", root: Key('b'));

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: null, root: Key('a'))));

        Assert.Null(Assert.Single(config.Scopes).CaFile);
    }

    [Fact]
    public async Task AScopeFileThatIsNotJson_IsIgnoredForAnExplicitScope()
    {
        WriteScopeFile(string.Empty, content: "{ not json");

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: null)));

        Assert.Null(Assert.Single(config.Scopes).CaFile);
    }

    [Fact]
    public async Task AScopeFileWithoutRootKey_IsIgnoredForAnExplicitScope()
    {
        WriteScopeFile(string.Empty, content: """
            {"scope":"scope-a","root_public_key":null,"node_id":"node-a","kind":"node","mailbox":"mbx0000000000a","nats_user":"U","ca_file":"scope-a.ca.pem",
             "hubs":[{"node_id":"h1","hub_leaf_urls":["nats-leaf://127.0.0.1:7422"],"app_websocket_urls":[]}]}
            """);

        var config = await ConfigLoader.LoadAsync(WriteConfig(scopes: ExplicitScope(caFile: null)));

        Assert.Null(Assert.Single(config.Scopes).CaFile);
    }

    private static string Key(char digit) => "04" + new string(digit, 128);

    private string WriteConfig(string scopes)
    {
        var path = Path.Combine(dir, "agent.json");
        File.WriteAllText(path, $$"""{ "node": "node-a", "state_dir": "{{dir}}"{{scopes}} }""");
        return path;
    }

    private static string ExplicitScope(string? caFile, string? root = null) =>
        """, "scopes": [ { "scope": "scope-a", "mailbox": "mbx0000000000a", "hubs": ["h1"], "hub_leaf_urls": ["nats-leaf://127.0.0.1:7422"]"""
        + (root is null ? string.Empty : $""", "root_public_key": "{root}" """)
        + (caFile is null ? string.Empty : $""", "ca_file": "{caFile}" """) + " } ]";

    // The shape thalmesh-id join --complete writes; extra is spliced in before the hubs. content replaces the whole file.
    private void WriteScopeFile(string extra, string node = "node-a", string? root = null, UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite, string? content = null)
    {
        var file = Path.Combine(dir, "scopes", "scope-a.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content ?? $$"""
            {"scope":"scope-a","root_public_key":"{{root ?? Key('a')}}","node_id":"{{node}}","kind":"node","mailbox":"mbx0000000000a","nats_user":"U",
            {{extra}}
             "hubs":[{"node_id":"h1","hub_leaf_urls":["nats-leaf://127.0.0.1:7422"],"app_websocket_urls":[]}]}
            """);
        File.SetUnixFileMode(file, mode);
    }
}
