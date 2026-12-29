namespace Thalmesh.Agent.Identity;

/// <summary>A valid, unrevoked node of a scope's roster (contracts 1.4/1.5, the NodeView of step 3's library).</summary>
public sealed record RosterNode(string Id, string Mailbox, bool IsApp, IReadOnlyList<string> Roles);
