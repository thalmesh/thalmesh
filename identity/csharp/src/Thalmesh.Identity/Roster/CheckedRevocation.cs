using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>A revocation record that passed V1-V4 on its own, with who signed it. ByAdmin is only set when ByRoot is false.</summary>
internal sealed record CheckedRevocation(ParsedRecord Parsed, RevocationRecord Record, KeyId Target, bool ByRoot, KeyId ByAdmin);
