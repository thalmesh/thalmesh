using NATS.Client.Core;
using NATS.NKeys;

namespace Thalmesh.Hub.Tests.Nats;

/// <summary>A throwaway NKEY user pair, created per test run; nothing is stored.</summary>
internal sealed record TestKey(string Public, string Seed)
{
    public static TestKey Create()
    {
        var kp = KeyPair.CreatePair(PrefixByte.User);
        return new TestKey(kp.GetPublicKey(), kp.GetSeed());
    }

    /// <summary>Connection options authenticating as this user, with an optional reply prefix.</summary>
    public NatsOpts Opts(string url, string? inboxPrefix = null) => NatsOpts.Default with
    {
        Url = url,
        AuthOpts = NatsAuthOpts.Default with { NKey = Public, Seed = Seed },
        InboxPrefix = inboxPrefix ?? "_INBOX",
        MaxReconnectRetry = 0,
        ConnectTimeout = TimeSpan.FromSeconds(3),
        RequestTimeout = TimeSpan.FromSeconds(3),
    };
}
