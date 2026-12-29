using Thalmesh.Identity.Roster;

namespace Thalmesh.Agent.Crypto;

/// <summary>One scope this node is enrolled in: its pinned root key (the trust anchor) and this node's id there.</summary>
public sealed record RosterScope(RootKey Root, string Self);
