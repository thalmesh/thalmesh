using Thalmesh.Agent.Crypto;

namespace Thalmesh.Agent.Host;

/// <summary>What the identity binding gives the agent: verified rosters, seal and open, and the node's keys per scope.</summary>
public sealed record IdentityParts(IdentityRosters Rosters, IdentityEnvelopeCrypto Crypto, IReadOnlyDictionary<string, ScopeKeys> Keys);
