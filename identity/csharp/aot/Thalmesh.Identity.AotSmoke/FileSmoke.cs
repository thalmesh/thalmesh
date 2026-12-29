using System.Runtime.Versioning;
using Thalmesh.Identity.Epoch;

namespace Thalmesh.Identity.AotSmoke;

/// <summary>Writes, lists and deletes an epoch key file: the synced writes call libc directly, which AOT has to link.</summary>
[UnsupportedOSPlatform("windows")]
internal static class FileSmoke
{
    internal static int Run(List<string> failures)
    {
        var dir = Path.Combine(Path.GetTempPath(), "thalmesh-aot-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new EpochFileStore(dir);
            var key = EpochKeyPair.Generate(1);
            store.Save(key);
            store.MarkSuperseded(key.Id, 2);
            var (keys, unreadable) = store.List();
            if (keys.Count != 1 || unreadable.Count != 0 || keys[0].SupersededAtUnixMs != 2 || keys[0].Id != key.Id)
            {
                failures.Add("epoch key file round trip");
            }

            store.Delete(key.Id);
            if (store.List().Keys.Count != 0)
            {
                failures.Add("epoch key file delete");
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }

        return 1;
    }
}
