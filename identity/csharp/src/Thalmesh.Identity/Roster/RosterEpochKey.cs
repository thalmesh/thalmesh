using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Roster;

/// <summary>A node's current epoch key from a valid EpochKeyRecord.</summary>
public sealed record RosterEpochKey(string NodeId, KeyId EpochKeyId, byte[] PublicKey, long CreatedAtUnixMs);
