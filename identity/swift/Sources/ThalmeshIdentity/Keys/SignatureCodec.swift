import Foundation

/// The signature input and the r||s form shared by every signature.
public enum SignatureCodec {
    /// Length of an r||s signature on P-256.
    public static let length = 64

    /// `context || 0x00 || message`.
    public static func input(context: String, message: Data) -> Data {
        var out = Data(context.utf8)
        out.append(0)
        out.append(message)
        return out
    }

    // The order n of P-256 and n/2, big-endian.
    private static let order: [UInt8] = bytes("ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551")
    private static let halfOrder: [UInt8] = bytes("7fffffff800000007fffffffffffffffde737d56d38bcf4279dce5617e3192a8")

    private static func bytes(_ hex: String) -> [UInt8] {
        Array(Data(hex: hex) ?? Data())
    }

    /// Checks a signer's output and returns its low-S form: exactly 64 bytes
    /// r||s with r and s in [1, n-1], and of s and n-s the smaller. Every
    /// place that signs with an `IdentitySigner` calls it, because a Secure
    /// Enclave key returns high S about half the time.
    public static func normalize(_ signature: Data) throws -> Data {
        guard signature.count == length else {
            throw IdentityError.signatureForm
        }
        let rBytes = Array(signature.prefix(32))
        let sBytes = Array(signature.suffix(32))
        guard inRange(rBytes), inRange(sBytes) else {
            throw IdentityError.signatureForm
        }
        guard halfOrder.lexicographicallyPrecedes(sBytes) else {
            return signature
        }
        var result = [UInt8](repeating: 0, count: 32)
        var borrow = 0
        for i in stride(from: 31, through: 0, by: -1) {
            var diff = Int(order[i]) - Int(sBytes[i]) - borrow
            borrow = diff < 0 ? 1 : 0
            if diff < 0 {
                diff += 256
            }
            result[i] = UInt8(diff)
        }
        return Data(rBytes) + Data(result)
    }

    /// 1 <= x < n.
    private static func inRange(_ x: [UInt8]) -> Bool {
        x.contains { $0 != 0 } && x.lexicographicallyPrecedes(order)
    }
}
