using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Seal;

/// <summary>One epoch public key to wrap the content key to.</summary>
public sealed record SealRecipient(KeyId EpochKeyId, byte[] PublicKey);
