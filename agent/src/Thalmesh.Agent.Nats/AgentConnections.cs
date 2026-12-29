using NATS.Client.Core;

namespace Thalmesh.Agent.Nats;

/// <summary>
/// The agent's connections to its own node server (contracts 2.1, 3.1): Agent in account AGENT (its buckets),
/// Local in account LOCAL (the local bridge and LOCAL_IN), and one per scope account (MAIL, with reply prefix
/// _INBOX_&lt;mailbox&gt;).
/// </summary>
public sealed record AgentConnections(INatsConnection Agent, INatsConnection Local, IReadOnlyDictionary<string, INatsConnection> Scopes);
