namespace Thalmesh.Agent.Tests.Integration;

/// <summary>A node's nkey users: the agent in LOCAL, in AGENT and in the scope account, and the host client.</summary>
internal sealed record NodeUsers((string Seed, string Public) Agent, (string Seed, string Public) AgentState, (string Seed, string Public) Scope, (string Seed, string Public) Host);
