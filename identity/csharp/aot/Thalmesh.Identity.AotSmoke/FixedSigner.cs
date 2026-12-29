using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.AotSmoke;

/// <summary>A signer that returns a fixed signature (the vectors carry Go's deterministic one).</summary>
internal sealed class FixedSigner(IdentityPublicKey publicKey, byte[] signature) : IIdentitySigner
{
    public IdentityPublicKey PublicKey { get; } = publicKey;

    public byte[] Sign(string context, ReadOnlySpan<byte> message) => signature;
}
