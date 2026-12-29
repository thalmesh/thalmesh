import Foundation
import ThalmeshMessaging

/// An `InboxStore` in one SQLite file: WAL, `synchronous=FULL` and full fsyncs, so a filed envelope is on disk
/// when `file` returns and survives a kill. One connection, owned by this actor; every call is one atomic
/// statement or transaction.
///
/// The plain `init(url:)` fails on a damaged file. `openRecovering(url:clock:)` moves a damaged file aside
/// and starts fresh.
public actor SQLiteInboxStore: InboxStore {
    let db: SQLiteDatabase

    /// The file a damaged database was moved to when this store started fresh; nil when none was.
    public nonisolated let recoveredFrom: URL?

    /// Opens the database at `url`, creating it and its schema when it is new.
    /// - Throws: for a damaged file, a database from a newer version of this library, or an I/O failure.
    public init(url: URL) throws {
        try self.init(url: url, recoveredFrom: nil)
    }

    init(url: URL, recoveredFrom: URL?) throws {
        let db = try SQLiteDatabase(path: url.path)
        do {
            try SQLiteSchema.configure(db)
        } catch {
            db.close()  // release the file now, so recovery can move it aside
            throw error
        }
        self.db = db
        self.recoveredFrom = recoveredFrom
    }

    /// Closes the database. Safe to call again; every later call on the store throws.
    public func close() {
        db.close()
    }

    public func file(_ entry: InboxEntry) throws -> Bool {
        let added = try db.run(
            """
            INSERT OR IGNORE INTO seen(key, scope, node, lane, seq, filed_at, body, signer)
            VALUES(?, ?, ?, ?, ?, ?, ?, ?)
            """,
            [
                .text(entry.key), .text(entry.lane.scope), .text(entry.lane.node), .text(entry.lane.lane),
                .seq(entry.seq), .int(entry.filedAt), .blob(entry.body), .blob(entry.signer),
            ])
        return added == 1
    }

    public func unfile(_ key: String) throws {
        try db.run("DELETE FROM seen WHERE key = ?", [.text(key)])
    }

    public func settle(_ key: String, at: Int64) throws {
        try db.run(
            "UPDATE seen SET body = NULL, signer = NULL, settled_at = ? WHERE key = ? AND settled_at IS NULL",
            [.int(at), .text(key)])
    }

    public func entry(_ key: String) throws -> InboxEntry? {
        try db.query(
            "SELECT \(Self.entryColumns) FROM seen WHERE key = ? AND settled_at IS NULL", [.text(key)], Self.entry(from:)
        ).first
    }

    public func unsettled(scope: String, after cursor: InboxCursor?, limit: Int) throws -> [InboxEntry] {
        guard limit > 0 else {
            return []
        }
        var args: [SQLiteValue] = [.text(scope)]
        var after = ""
        if let cursor {
            after = "AND (node, lane, seq, key) > (?, ?, ?, ?)"
            args += [.text(cursor.node), .text(cursor.lane), .seq(cursor.seq), .text(cursor.key)]
        }
        return try db.query(
            """
            SELECT \(Self.entryColumns) FROM seen WHERE scope = ? AND settled_at IS NULL \(after)
            ORDER BY node, lane, seq, key LIMIT ?
            """,
            args + [.int(Int64(limit))], Self.entry(from:))
    }

    /// Whether `key` is known, settled or not (for tests and tools).
    public func contains(_ key: String) throws -> Bool {
        try !db.query("SELECT 1 FROM seen WHERE key = ?", [.text(key)]) { $0.int(0) }.isEmpty
    }

    /// The value of a PRAGMA on this connection (for tests and tools).
    func pragma(_ name: String) throws -> String? {
        try db.text("PRAGMA \(name)")
    }

    private static let entryColumns = "key, scope, node, lane, seq, filed_at, body, signer"

    private static func entry(from row: SQLiteStatement) -> InboxEntry {
        InboxEntry(
            key: row.text(0), lane: LaneKey(scope: row.text(1), node: row.text(2), lane: row.text(3)),
            seq: row.seq(4), filedAt: row.int(5), body: row.blob(6), signer: row.blob(7))
    }
}
