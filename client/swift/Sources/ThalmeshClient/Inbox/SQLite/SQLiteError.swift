import Foundation
import SQLite3

/// A failed SQLite call: its result code and SQLite's message. This library's own failures use negative codes.
struct SQLiteError: Error, CustomStringConvertible {
    /// SQLite's result code, or a negative code of this library (-1 newer schema, -2 a setting did not
    /// take effect, -3 closed, -4 negative schema version).
    let code: Int32
    let message: String

    /// What every call on a closed database throws.
    static let closed = SQLiteError(code: -3, message: "the database is closed")

    var description: String {
        "SQLite error \(code): \(message)"
    }

    /// Whether the file is damaged or not a database at all (the primary code, extended codes masked off).
    var isCorruption: Bool {
        let primary = code & 0xFF
        return primary == SQLITE_CORRUPT || primary == SQLITE_NOTADB
    }
}
