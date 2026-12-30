import Foundation

/// Just enough DER to read one X.509 field: walks tag-length-value elements with single-byte tags and definite
/// lengths in their shortest form. Anything else (indefinite lengths, lengths past the end) reads as nil.
struct DERReader {
    /// One element: its tag byte and the bytes of its value.
    struct Element {
        let tag: UInt8
        let value: Data
    }

    /// Deeper than any certificate nests; it bounds the recursion of `isStrict`.
    private static let maxDepth = 16

    private let bytes: [UInt8]
    private var position = 0

    init(_ data: Data) {
        bytes = [UInt8](data)
    }

    var atEnd: Bool {
        position >= bytes.count
    }

    /// Reads the next element, or nil when the input is not well-formed.
    mutating func next() -> Element? {
        guard position + 2 <= bytes.count else {
            return nil
        }
        let tag = bytes[position]
        guard tag & 0x1f != 0x1f else {
            return nil
        }
        var length = Int(bytes[position + 1])
        var cursor = position + 2
        if length & 0x80 != 0 {
            let count = length & 0x7f
            guard count >= 1, count <= 4, cursor + count <= bytes.count else {
                return nil
            }
            length = 0
            for byte in bytes[cursor..<cursor + count] {
                length = length << 8 | Int(byte)
            }
            guard bytes[cursor] != 0, length >= 0x80 else {
                return nil
            }
            cursor += count
        }
        guard length <= bytes.count - cursor else {
            return nil
        }
        position = cursor + length
        return Element(tag: tag, value: Data(bytes[cursor..<cursor + length]))
    }

    /// All elements inside a constructed value, or nil when any is malformed.
    static func children(of value: Data) -> [Element]? {
        var reader = DERReader(value)
        var out: [Element] = []
        while !reader.atEnd {
            guard let element = reader.next() else {
                return nil
            }
            out.append(element)
        }
        return out
    }

    /// Whether every element of `value`, at any depth, is well-formed, with its integers in their shortest form and
    /// its booleans 00 or FF. What is inside strings (an extension's value, a key) is not looked at.
    static func isStrict(_ value: Data, depth: Int = 0) -> Bool {
        guard depth <= maxDepth, let elements = children(of: value) else {
            return false
        }
        return elements.allSatisfy { element in
            switch element.tag {
            case 0x01:
                return element.value == Data([0x00]) || element.value == Data([0xff])
            case 0x02:
                return isShortestInteger([UInt8](element.value))
            default:
                return element.tag & 0x20 == 0 || isStrict(element.value, depth: depth + 1)
            }
        }
    }

    private static func isShortestInteger(_ bytes: [UInt8]) -> Bool {
        guard bytes.count > 1 else {
            return bytes.count == 1
        }
        return !(bytes[0] == 0x00 && bytes[1] < 0x80) && !(bytes[0] == 0xff && bytes[1] >= 0x80)
    }
}
