import Foundation

/// Just enough DER to read one X.509 field: walks tag-length-value elements with single-byte tags and definite
/// lengths. Anything else (indefinite lengths, lengths past the end) reads as nil.
struct DERReader {
    /// One element: its tag byte and the bytes of its value.
    struct Element {
        let tag: UInt8
        let value: Data
    }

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
}
