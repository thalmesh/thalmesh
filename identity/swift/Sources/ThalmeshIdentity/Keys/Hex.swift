import Foundation

extension Data {
    /// Parses lowercase or uppercase hex; nil on odd length or a bad digit.
    init?(hex: String) {
        let chars = Array(hex.utf8)
        guard chars.count % 2 == 0 else {
            return nil
        }
        var out = Data(capacity: chars.count / 2)
        var index = 0
        while index < chars.count {
            guard let hi = Self.nibble(chars[index]), let lo = Self.nibble(chars[index + 1]) else {
                return nil
            }
            out.append(hi << 4 | lo)
            index += 2
        }
        self = out
    }

    /// Lowercase hex.
    var hexString: String {
        map { String(format: "%02x", $0) }.joined()
    }

    private static func nibble(_ c: UInt8) -> UInt8? {
        switch c {
        case 0x30...0x39: return c - 0x30
        case 0x61...0x66: return c - 0x61 + 10
        case 0x41...0x46: return c - 0x41 + 10
        default: return nil
        }
    }
}
