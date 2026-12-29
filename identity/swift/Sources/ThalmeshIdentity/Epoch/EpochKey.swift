import CryptoKit
import Foundation

/// One of the device's own epoch keys: an HPKE DHKEM(P-256) key pair,
/// generated fresh from the CSPRNG at each rotation and never derived from a
/// long-lived secret. Storage is the app's: use `rawRepresentation` or
/// `pemRepresentation`.
public struct EpochKey: Sendable {
    /// The epoch_key_id of `publicKey`.
    public let id: KeyID
    /// The private key, for opening wraps.
    public let privateKey: P256.KeyAgreement.PrivateKey
    /// When the key was created, unix ms.
    public let createdAtUnixMs: Int64
    /// When the successor's publish succeeded, unix ms; 0 while it has none.
    /// The 8-day retention counts from here (contracts 1.3).
    public let supersededAtUnixMs: Int64

    /// Wraps an existing key.
    public init(privateKey: P256.KeyAgreement.PrivateKey, createdAtUnixMs: Int64, supersededAtUnixMs: Int64 = 0) {
        self.privateKey = privateKey
        self.createdAtUnixMs = createdAtUnixMs
        self.supersededAtUnixMs = supersededAtUnixMs
        self.id = KeyID.epoch(publicKey: privateKey.publicKey.x963Representation)
    }

    /// Makes a fresh key from the CSPRNG.
    public static func generate(nowUnixMs: Int64) -> EpochKey {
        EpochKey(privateKey: P256.KeyAgreement.PrivateKey(), createdAtUnixMs: nowUnixMs)
    }

    /// Rebuilds a key from its 32-byte private scalar.
    public init(scalar: Data, createdAtUnixMs: Int64, supersededAtUnixMs: Int64 = 0) throws {
        self.init(
            privateKey: try P256.KeyAgreement.PrivateKey(rawRepresentation: scalar),
            createdAtUnixMs: createdAtUnixMs,
            supersededAtUnixMs: supersededAtUnixMs)
    }

    /// The same key, marked superseded at `atUnixMs`.
    public func superseded(at atUnixMs: Int64) -> EpochKey {
        EpochKey(privateKey: privateKey, createdAtUnixMs: createdAtUnixMs, supersededAtUnixMs: atUnixMs)
    }

    /// The 65-byte SEC1 public key.
    public var publicKey: Data {
        privateKey.publicKey.x963Representation
    }

    /// The 32-byte private scalar.
    public var rawRepresentation: Data {
        privateKey.rawRepresentation
    }

    /// The PKCS#8 PEM (`PRIVATE KEY`) of the key.
    public var pemRepresentation: String {
        privateKey.pemRepresentation
    }
}
