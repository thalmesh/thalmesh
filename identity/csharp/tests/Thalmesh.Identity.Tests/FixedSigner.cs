using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Tests;

/// <summary>A signer that returns a fixed signature, so vectors made with Go's deterministic signatures can be reproduced.</summary>
internal sealed class FixedSigner(IdentityPublicKey publicKey, byte[] signature) : IIdentitySigner
{
    public IdentityPublicKey PublicKey { get; } = publicKey;

    public byte[] Sign(string context, ReadOnlySpan<byte> message) => signature;
}
