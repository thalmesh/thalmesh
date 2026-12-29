using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>A root-signed admin record with its parsed key.</summary>
internal sealed record AdminKey(AdminRecord Record, IdentityPublicKey PublicKey);
