using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>A valid, unrevoked NodeRecord with its parsed key.</summary>
public sealed record NodeView(NodeRecord Record, KeyId KeyId, IdentityPublicKey PublicKey);
