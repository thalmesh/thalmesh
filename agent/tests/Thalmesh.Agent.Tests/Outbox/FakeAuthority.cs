using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Tests.Outbox;

internal sealed class FakeAuthority : IAckAuthority
{
    public Dictionary<string, string> Holders { get; } = [];

    public bool HoldsRole(string scope, string role, string node) =>
        Holders.TryGetValue(scope + "/" + role, out var holder) && holder == node;
}
