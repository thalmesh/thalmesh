import Foundation
import SQLite3

/// One SQLite connection with only what the inbox store needs. It is not thread-safe: the owner (an actor)
/// serialises every call. `close()` ends the connection; it also closes when the object is released.
final class SQLiteDatabase {
    private var handle: OpaquePointer?

    /// Opens (and creates) the file with a 5 s busy timeout.
    init(path: String) throws {
        var opened: OpaquePointer?
        let code = sqlite3_open_v2(path, &opened, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, nil)
        guard code == SQLITE_OK, let opened else {
            let message = opened.map { String(cString: sqlite3_errmsg($0)) } ?? "cannot open \(path)"
            sqlite3_close_v2(opened)
            throw SQLiteError(code: code, message: message)
        }
        handle = opened
        let timeout = sqlite3_busy_timeout(opened, 5000)
        guard timeout == SQLITE_OK else {
            close()
            throw SQLiteError(code: timeout, message: "cannot set the busy timeout")
        }
    }

    deinit {
        close()
    }

    /// Closes the connection. Safe to call again; every later call throws `SQLiteError.closed`.
    func close() {
        sqlite3_close_v2(handle)
        handle = nil
    }

    private func open() throws -> OpaquePointer {
        guard let handle else {
            throw SQLiteError.closed
        }
        return handle
    }

    /// Runs one or more statements without parameters.
    func execute(_ sql: String) throws {
        let handle = try open()
        var message: UnsafeMutablePointer<CChar>?
        let code = sqlite3_exec(handle, sql, nil, nil, &message)
        guard code == SQLITE_OK else {
            let text = message.map { String(cString: $0) } ?? "exec failed"
            sqlite3_free(message)
            throw SQLiteError(code: code, message: text)
        }
    }

    /// Runs a statement and returns how many rows it changed.
    @discardableResult
    func run(_ sql: String, _ args: [SQLiteValue] = []) throws -> Int {
        let handle = try open()
        let statement = try SQLiteStatement(db: handle, sql: sql, args: args)
        while try statement.step() {}
        return Int(sqlite3_changes(handle))
    }

    /// Runs a query and maps each row.
    func query<T>(_ sql: String, _ args: [SQLiteValue] = [], _ map: (SQLiteStatement) throws -> T) throws -> [T] {
        let statement = try SQLiteStatement(db: try open(), sql: sql, args: args)
        var rows: [T] = []
        while try statement.step() {
            rows.append(try map(statement))
        }
        return rows
    }

    /// The first column of the first row as text; nil when there is no row.
    func text(_ sql: String) throws -> String? {
        try query(sql) { $0.text(0) }.first
    }

    /// Runs `body` in one transaction that takes the write lock at once: committed when it returns, rolled
    /// back when it throws.
    func transaction<T>(_ body: () throws -> T) throws -> T {
        try execute("BEGIN IMMEDIATE")
        do {
            let result = try body()
            try execute("COMMIT")
            return result
        } catch {
            try? execute("ROLLBACK")
            throw error
        }
    }
}
