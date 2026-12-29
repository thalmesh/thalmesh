import Foundation

/// Signs with an identity key. The phone's key lives in the Secure Enclave,
/// so signing is behind a protocol; `SoftwareSigner` is the software form.
public protocol IdentitySigner: Sendable {
    /// The public half.
    var publicKey: IdentityPublicKey { get }

    /// Returns a 64-byte r||s signature over `context || 0x00 || message`.
    /// Low S is not required of an implementation: callers use `signNormalized`.
    func sign(context: String, message: Data) throws -> Data
}

extension IdentitySigner {
    /// Signs and returns the checked, low-S signature: exactly 64 bytes with
    /// r and s in [1, n-1], else it throws. Every signature the library
    /// produces goes through here.
    func signNormalized(context: String, message: Data) throws -> Data {
        try SignatureCodec.normalize(try sign(context: context, message: message))
    }
}
