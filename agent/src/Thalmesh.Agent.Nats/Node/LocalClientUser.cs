namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// A local client program's user in the LOCAL account (contracts 2.1): its nkey public key, its name (also its
/// reply prefix _INBOX_&lt;name&gt; and its LOCAL_IN durable) and the further durables its handlers use.
/// </summary>
public sealed record LocalClientUser(string Name, string NKey, IReadOnlyList<string> Durables);
