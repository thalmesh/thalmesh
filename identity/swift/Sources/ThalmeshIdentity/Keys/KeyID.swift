import CryptoKit
import Foundation

/// A 16-byte key id, written as 32 lowercase hex characters.
public struct KeyID: Hashable, Comparable, Sendable, CustomStringConvertible {
    /// Length of every key id in bytes.
    public static let length = 16

    /// Context of signing-key ids (scope root, admin keys, identity keys).
    public static let identityContext = "thalmesh.v1.identity-key-id"
    /// Context of epoch-key ids.
    public static let epochContext = "thalmesh.v1.epoch-key-id"

    /// The 16 id bytes.
    public let bytes: Data

    /// Wraps a 16-byte wire key id; nil for any other length.
    public init?(bytes: Data) {
        guard bytes.count == Self.length else {
            return nil
        }
        self.bytes = Data(bytes)
    }

    /// Parses the 32-character lowercase hex form (upper case is refused).
    public init?(hex: String) {
        guard hex.utf8.count == 2 * Self.length,
              !hex.utf8.contains(where: { $0 >= 0x41 && $0 <= 0x46 }),
              let data = Data(hex: hex)
        else {
            return nil
        }
        self.bytes = data
    }

    private init(valid bytes: Data) {
        self.bytes = bytes
    }

    /// `SHA-256(context || 0x00 || publicKey)[0:16]`.
    public static func derive(context: String, publicKey: Data) -> KeyID {
        var hash = SHA256()
        hash.update(data: Data(context.utf8))
        hash.update(data: Data([0]))
        hash.update(data: publicKey)
        return KeyID(valid: Data(hash.finalize().prefix(length)))
    }

    /// Key id of a SEC1 signing public key.
    public static func identity(publicKey: Data) -> KeyID {
        derive(context: identityContext, publicKey: publicKey)
    }

    /// Key id of a SEC1 epoch public key.
    public static func epoch(publicKey: Data) -> KeyID {
        derive(context: epochContext, publicKey: publicKey)
    }

    /// Lowercase hex form.
    public var description: String {
        bytes.hexString
    }

    public static func < (lhs: KeyID, rhs: KeyID) -> Bool {
        lhs.bytes.lexicographicallyPrecedes(rhs.bytes)
    }
}
