using NATS.Client.Core;
using NATS.NKeys;

namespace Thalmesh.Hub.Service;

/// <summary>Reads an NKEY seed file into connection credentials without printing or logging it.</summary>
public static class SeedFile
{
    /// <summary>Auth options for the user whose seed is the first line starting with "SU" in path.</summary>
    public static NatsAuthOpts Read(string path)
    {
        var seed = File.ReadLines(path).Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("SU", StringComparison.Ordinal))
            ?? throw new InvalidDataException($"{path} holds no user seed");
        var pub = KeyPair.FromSeed(seed).GetPublicKey();
        return NatsAuthOpts.Default with { NKey = pub, Seed = seed };
    }
}
