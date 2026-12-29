import CryptoKit
import Foundation

/// A software identity key over CryptoKit's P-256.
public struct SoftwareSigner: IdentitySigner {
    private let privateKey: P256.Signing.PrivateKey

    /// Wraps an existing CryptoKit key.
    public init(privateKey: P256.Signing.PrivateKey) {
        self.privateKey = privateKey
    }

    /// Makes a new key.
    public init() {
        self.init(privateKey: P256.Signing.PrivateKey())
    }

    /// Parses a 32-byte big-endian scalar.
    public init(scalar: Data) throws {
        self.init(privateKey: try P256.Signing.PrivateKey(rawRepresentation: scalar))
    }

    /// The 32-byte scalar, for the device's key store.
    public var rawRepresentation: Data {
        privateKey.rawRepresentation
    }

    public var publicKey: IdentityPublicKey {
        IdentityPublicKey(key: privateKey.publicKey)
    }

    public func sign(context: String, message: Data) throws -> Data {
        let sig = try privateKey.signature(for: SignatureCodec.input(context: context, message: message))
        return try SignatureCodec.normalize(sig.rawRepresentation)
    }
}
