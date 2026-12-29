import Foundation
import SQLite3

/// One prepared statement with its parameters bound. Finalised when released. While stepping, the column
/// readers give the current row.
final class SQLiteStatement {
    private let handle: OpaquePointer
    private let db: OpaquePointer
    private static let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)

    init(db: OpaquePointer, sql: String, args: [SQLiteValue]) throws {
        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK, let statement else {
            throw SQLiteError(code: sqlite3_errcode(db), message: String(cString: sqlite3_errmsg(db)))
        }
        self.db = db
        self.handle = statement
        for (index, value) in args.enumerated() {
            try bind(value, at: Int32(index + 1))
        }
    }

    deinit {
        sqlite3_finalize(handle)
    }

    /// Advances to the next row. Returns false once the statement is done.
    func step() throws -> Bool {
        let code = sqlite3_step(handle)
        switch code {
        case SQLITE_ROW:
            return true
        case SQLITE_DONE:
            return false
        default:
            throw SQLiteError(code: code, message: String(cString: sqlite3_errmsg(db)))
        }
    }

    func int(_ column: Int32) -> Int64 {
        sqlite3_column_int64(handle, column)
    }

    /// A seq column written with `SQLiteValue.seq`.
    func seq(_ column: Int32) -> UInt64 {
        UInt64(bitPattern: int(column)) ^ SQLiteValue.signBit
    }

    func text(_ column: Int32) -> String {
        guard let bytes = sqlite3_column_text(handle, column) else {
            return ""
        }
        let count = Int(sqlite3_column_bytes(handle, column))
        return String(decoding: UnsafeBufferPointer(start: bytes, count: count), as: UTF8.self)
    }

    func blob(_ column: Int32) -> Data {
        guard let bytes = sqlite3_column_blob(handle, column) else {
            return Data()
        }
        return Data(bytes: bytes, count: Int(sqlite3_column_bytes(handle, column)))
    }

    private func bind(_ value: SQLiteValue, at index: Int32) throws {
        let code: Int32
        switch value {
        case .int(let number):
            code = sqlite3_bind_int64(handle, index, number)
        case .text(let string):
            // Bound with its byte length, so a NUL inside the text survives.
            code = string.withCString {
                sqlite3_bind_text(handle, index, $0, Int32(string.utf8.count), Self.transient)
            }
        case .blob(let data):
            code = data.isEmpty
                ? sqlite3_bind_zeroblob(handle, index, 0)
                : data.withUnsafeBytes { sqlite3_bind_blob(handle, index, $0.baseAddress, Int32($0.count), Self.transient) }
        case .null:
            code = sqlite3_bind_null(handle, index)
        }
        guard code == SQLITE_OK else {
            throw SQLiteError(code: code, message: String(cString: sqlite3_errmsg(db)))
        }
    }
}
