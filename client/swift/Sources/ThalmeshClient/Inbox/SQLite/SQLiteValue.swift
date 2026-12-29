import Foundation

/// A value bound to a statement parameter.
enum SQLiteValue {
    case int(Int64)
    case text(String)
    case blob(Data)
    case null

    /// The sign bit of a `UInt64`.
    static let signBit: UInt64 = 0x8000_0000_0000_0000

    /// A seq as SQLite stores it. The sign bit is flipped so that signed comparison in SQL orders seqs as
    /// unsigned numbers, for every `UInt64`.
    static func seq(_ seq: UInt64) -> SQLiteValue {
        .int(Int64(bitPattern: seq ^ signBit))
    }

    /// An optional blob: nil binds NULL.
    static func blob(_ data: Data?) -> SQLiteValue {
        data.map { .blob($0) } ?? .null
    }
}
