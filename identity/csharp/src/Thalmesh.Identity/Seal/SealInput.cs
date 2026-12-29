using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Seal;

/// <summary>What Seal needs; the routing header is derived from the Body.</summary>
/// <param name="Body">A serialized Body.</param>
/// <param name="Recipients">The epoch keys to wrap to; v1 senders pass exactly one.</param>
/// <param name="Signer">The sender's identity key.</param>
public sealed record SealInput(byte[] Body, IReadOnlyList<SealRecipient> Recipients, IIdentitySigner Signer);
