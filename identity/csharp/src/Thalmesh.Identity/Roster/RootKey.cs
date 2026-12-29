using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Roster;

/// <summary>A scope's trust anchor, pinned in every node's and app's config.</summary>
public sealed record RootKey(string Scope, IdentityPublicKey PublicKey);
