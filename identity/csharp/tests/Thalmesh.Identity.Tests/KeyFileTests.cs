using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;
using Xunit;

namespace Thalmesh.Identity.Tests;

/// <summary>
/// Key files across languages: every language writes the keys of keyfiles/expected.json to keyfiles/&lt;lang&gt;/
/// and loads the files of every language (identity/testdata/keyfiles).
/// Set THALMESH_WRITE_KEYFILES=1 to (re)write keyfiles/csharp.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class KeyFileTests
{
    [Fact]
    public void WritesAndReloadsItsOwnKeyFiles()
    {
        using var scratch = new ScratchDir();
        Write(scratch.Path);
        Check(scratch.Path);
        if (Environment.GetEnvironmentVariable("THALMESH_WRITE_KEYFILES") == "1")
        {
            Write(Path.Combine(KeyFilesRoot(), "csharp"));
        }
    }

    [Fact]
    public void LoadsTheKeyFilesOfEveryLanguage()
    {
        var dirs = Directory.GetDirectories(KeyFilesRoot());
        Assert.Contains(dirs, d => Path.GetFileName(d) == "go");
        foreach (var dir in dirs)
        {
            Check(dir);
        }
    }

    private static JsonElement Expected() =>
        JsonDocument.Parse(File.ReadAllBytes(Path.Combine(KeyFilesRoot(), "expected.json"))).RootElement;

    private static string KeyFilesRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "testdata", "keyfiles"));

    private static void Write(string dir)
    {
        var e = Expected();
        using (var id = IdentityPrivateKey.FromScalar(e.Bytes("identity_private_scalar")))
        {
            id.Save(Path.Combine(dir, "identity.key"));
        }

        var epoch = EpochKeyPair.FromScalar(e.Bytes("epoch_private_scalar"), e.GetProperty("epoch_created_at_unix_ms").GetInt64());
        var store = new EpochFileStore(Path.Combine(dir, "epoch"));
        store.Save(epoch);
        store.MarkSuperseded(epoch.Id, e.GetProperty("epoch_superseded_at_unix_ms").GetInt64());
    }

    private static void Check(string dir)
    {
        var e = Expected();
        using (var id = IdentityPrivateKey.Load(Path.Combine(dir, "identity.key")))
        {
            Assert.Equal(e.Text("identity_key_id"), Convert.ToHexStringLower(id.PublicKey.KeyId.Span));
        }

        var (keys, unreadable) = new EpochFileStore(Path.Combine(dir, "epoch")).List();
        Assert.Empty(unreadable);
        var key = Assert.Single(keys);
        Assert.Equal(e.Text("epoch_key_id"), Convert.ToHexStringLower(key.Id.Span));
        Assert.Equal(e.GetProperty("epoch_created_at_unix_ms").GetInt64(), key.CreatedAtUnixMs);
        Assert.Equal(e.GetProperty("epoch_superseded_at_unix_ms").GetInt64(), key.SupersededAtUnixMs);
    }
}
