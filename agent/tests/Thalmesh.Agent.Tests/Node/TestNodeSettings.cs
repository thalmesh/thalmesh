using NATS.NKeys;
using Thalmesh.Agent.Nats.Node;

namespace Thalmesh.Agent.Tests.Node;

/// <summary>Fresh nkeys and node settings for tests.</summary>
internal static class TestNodeSettings
{
    public static (string Seed, string Public) NewUser()
    {
        using var pair = KeyPair.CreatePair(PrefixByte.User);
        return (pair.GetSeed(), pair.GetPublicKey());
    }

    public static NodeServerSettings Create(string dir, string listen, string monitor, IReadOnlyList<NodeScopeLink> scopes, params LocalClientUser[] clients) => new()
    {
        Node = "node-a",
        Listen = listen,
        Monitor = monitor,
        PidFile = Path.Combine(dir, "server.pid"),
        StoreDir = Path.Combine(dir, "js"),
        AgentNKey = NewUser().Public,
        AgentStateNKey = NewUser().Public,
        Clients = clients,
        Scopes = scopes,
    };

    public static NodeScopeLink Scope(string scope, params string[] urls) =>
        new(scope, NewUser().Public, urls, NewUser().Seed);
}
