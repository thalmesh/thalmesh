namespace Thalmesh.Identity.Keys;

/// <summary>
/// Signs with an identity key. The phone's key lives in the Secure Enclave, so signing is behind an
/// interface; <see cref="IdentityPrivateKey"/> is the software implementation.
/// </summary>
public interface IIdentitySigner
{
    /// <summary>The public half.</summary>
    IdentityPublicKey PublicKey { get; }

    /// <summary>Returns a 64-byte r||s signature over <see cref="IdentityPublicKey.SignatureInput"/>.</summary>
    byte[] Sign(string context, ReadOnlySpan<byte> message);
}
