import CryptoKit
import Foundation

/// A P-256 signing public key in SEC1 uncompressed form.
public struct IdentityPublicKey: Sendable, Equatable {
    /// The CryptoKit key.
    public let key: P256.Signing.PublicKey
    /// The 65-byte SEC1 uncompressed point.
    public let sec1: Data

    /// Parses a 65-byte SEC1 uncompressed point and checks that it is on P-256.
    public init(sec1: Data) throws {
        self.key = try P256.Signing.PublicKey(x963Representation: sec1)
        self.sec1 = Data(sec1)
    }

    /// Wraps a CryptoKit key.
    public init(key: P256.Signing.PublicKey) {
        self.key = key
        self.sec1 = key.x963Representation
    }

    /// The identity key id of this key.
    public var keyID: KeyID {
        KeyID.identity(publicKey: sec1)
    }

    /// Checks a 64-byte r||s signature over `context || 0x00 || message`.
    /// Both the low-S and the high-S form verify; r or s out of range does not.
    public func verify(context: String, message: Data, signature: Data) -> Bool {
        guard let low = try? SignatureCodec.normalize(signature),
              let sig = try? P256.Signing.ECDSASignature(rawRepresentation: low)
        else {
            return false
        }
        return key.isValidSignature(sig, for: SignatureCodec.input(context: context, message: message))
    }

    public static func == (lhs: IdentityPublicKey, rhs: IdentityPublicKey) -> Bool {
        lhs.sec1 == rhs.sec1
    }
}
