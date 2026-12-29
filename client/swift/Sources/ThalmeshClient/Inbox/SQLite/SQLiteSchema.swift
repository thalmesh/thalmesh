import Foundation
import SQLite3

/// The settings and the schema of the inbox database; `user_version` numbers the schema. The outbox database
/// uses the same settings with its own steps.
enum SQLiteSchema {
    /// Step `v` upgrades a database at `user_version` v to v + 1. Never edit a released step; add one.
    static let steps: [String] = [
        """
        CREATE TABLE seen(
            key TEXT PRIMARY KEY NOT NULL,
            scope TEXT NOT NULL, node TEXT NOT NULL, lane TEXT NOT NULL,
            seq INTEGER NOT NULL, filed_at INTEGER NOT NULL,
            body BLOB, signer BLOB,
            settled_at INTEGER);
        CREATE INDEX seen_unsettled_order ON seen(scope, node, lane, seq, key) WHERE settled_at IS NULL;
        CREATE INDEX seen_settled_at ON seen(settled_at) WHERE settled_at IS NOT NULL;
        CREATE TABLE floors(
            scope TEXT NOT NULL, node TEXT NOT NULL, lane TEXT NOT NULL,
            floor_seq INTEGER NOT NULL, stamp INTEGER NOT NULL,
            PRIMARY KEY(scope, node, lane));
        CREATE TABLE skipped(
            scope TEXT NOT NULL, node TEXT NOT NULL, lane TEXT NOT NULL,
            from_seq INTEGER NOT NULL, to_seq INTEGER NOT NULL, stamp INTEGER NOT NULL);
        CREATE INDEX skipped_lane ON skipped(scope, node, lane);
        """
    ]

    /// Turns on WAL and the strictest sync, checks the file and brings the schema up to date. Throws
    /// `SQLITE_CORRUPT` for a damaged file, and a negative code when the file is not usable as it is.
    static func configure(_ db: SQLiteDatabase, steps: [String] = steps) throws {
        _ = try db.text("PRAGMA journal_mode=WAL")
        guard try db.text("PRAGMA quick_check") == "ok" else {
            throw SQLiteError(code: SQLITE_CORRUPT, message: "quick_check failed")
        }
        try db.execute(
            """
            PRAGMA synchronous=FULL;
            PRAGMA fullfsync=ON;
            PRAGMA checkpoint_fullfsync=ON;
            PRAGMA journal_size_limit=4194304;
            """)
        for (name, value) in [("journal_mode", "wal"), ("synchronous", "2"), ("fullfsync", "1")] {
            let actual = try db.text("PRAGMA \(name)")?.lowercased()
            guard actual == value else {
                throw SQLiteError(code: -2, message: "\(name) is \(actual ?? "unset"), wanted \(value)")
            }
        }
        try migrate(db, steps: steps)
    }

    /// Runs the steps after the database's `user_version`, each in its own transaction together with the new
    /// version. The version is read again once the transaction holds the write lock, so two processes opening
    /// a new file at once do not both migrate. A database newer than the steps (or with a negative version) is
    /// refused and left alone.
    static func migrate(_ db: SQLiteDatabase, steps: [String]) throws {
        while try migrateNext(db, steps: steps) {}
    }

    /// Runs the next step if there is one; false when the database is up to date.
    private static func migrateNext(_ db: SQLiteDatabase, steps: [String]) throws -> Bool {
        guard try version(db, knowing: steps.count) < steps.count else {
            return false
        }
        return try db.transaction {
            let current = try version(db, knowing: steps.count)
            guard current < steps.count else {
                return false
            }
            try db.execute(steps[current])
            try db.execute("PRAGMA user_version = \(current + 1)")
            return true
        }
    }

    private static func version(_ db: SQLiteDatabase, knowing count: Int) throws -> Int {
        let version = Int(try db.text("PRAGMA user_version") ?? "0") ?? 0
        guard version >= 0 else {
            throw SQLiteError(code: -4, message: "the database has a negative version (\(version))")
        }
        guard version <= count else {
            throw SQLiteError(code: -1, message: "the database is version \(version), this app knows up to \(count)")
        }
        return version
    }
}
