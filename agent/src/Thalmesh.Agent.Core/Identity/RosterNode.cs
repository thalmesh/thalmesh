namespace Thalmesh.Agent.Identity;

/// <summary>
/// A valid, unrevoked node of a scope's roster (contracts 1.4/1.5, the NodeView of step 3's library). IdentityKeyId is
/// the key id of its identity key, 32 lower-case hex digits.
/// </summary>
public sealed record RosterNode(string Id, string Mailbox, bool IsApp, IReadOnlyList<string> Roles, string IdentityKeyId);
