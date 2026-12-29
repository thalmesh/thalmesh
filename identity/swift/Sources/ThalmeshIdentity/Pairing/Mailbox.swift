import Foundation
import Security

/// Mailbox ids (contracts 1.1): random per node and scope, never derived
/// from the node id.
public enum Mailbox {
    /// The length of a new mailbox id.
    public static let length = 20

    /// Draws a mailbox id: 13 random bytes from the system CSPRNG in
    /// lowercase base32 (RFC 4648 alphabet), the first 20 characters; the
    /// same construction as Go's pairing.NewMailbox.
    public static func generate() throws -> String {
        var raw = [UInt8](repeating: 0, count: 13)
        guard SecRandomCopyBytes(kSecRandomDefault, raw.count, &raw) == errSecSuccess else {
            throw IdentityError.random
        }
        return String(base32(raw).prefix(length))
    }

    /// RFC 4648 base32 without padding, lowercase.
    static func base32(_ bytes: [UInt8]) -> String {
        let alphabet = Array("abcdefghijklmnopqrstuvwxyz234567")
        var out = ""
        var buffer = 0
        var bits = 0
        for b in bytes {
            buffer = (buffer << 8) | Int(b)
            bits += 8
            while bits >= 5 {
                out.append(alphabet[(buffer >> (bits - 5)) & 31])
                bits -= 5
            }
        }
        if bits > 0 {
            out.append(alphabet[(buffer << (5 - bits)) & 31])
        }
        return out
    }
}
