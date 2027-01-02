import Foundation

/// An `OutboxStore` in its own SQLite file (`outbox.sqlite`, next to the inbox's): WAL, `synchronous=FULL` and
/// full fsyncs, so a filed entry is on disk when `put` returns and survives a kill. One connection, owned by
/// this actor; every call is one atomic statement or transaction.
///
/// It has its own file, not tables in the inbox's, so the two stores recover independently: a damaged inbox
/// file costs dedup state, a damaged outbox file costs unsent messages, and neither should drag the other
/// along; the schema steps and `user_version` of each stay separate too.
///
/// The plain `init(url:)` fails on a damaged file. `openRecovering(url:clock:)` moves a damaged file aside
/// and starts fresh.
public actor SQLiteOutboxStore: OutboxStore {
    let db: SQLiteDatabase

    /// The file a damaged database was moved to when this store started fresh; nil when none was.
    public nonisolated let recoveredFrom: URL?

    /// Step `v` upgrades a database at `user_version` v to v + 1. Never edit a released step; add one.
    static let steps: [String] = [
        """
        CREATE TABLE outbox(
            scope TEXT NOT NULL, envelope_id BLOB NOT NULL,
            node TEXT NOT NULL, subject TEXT NOT NULL, payload BLOB NOT NULL,
            deadline INTEGER NOT NULL, once INTEGER NOT NULL,
            last_sent INTEGER NOT NULL, attempts INTEGER NOT NULL, interval INTEGER NOT NULL,
            PRIMARY KEY(scope, envelope_id)) WITHOUT ROWID;
        CREATE INDEX outbox_due ON outbox(scope, last_sent, envelope_id);
        CREATE TABLE seqs(
            scope TEXT NOT NULL, lane TEXT NOT NULL, last_seq INTEGER NOT NULL,
            PRIMARY KEY(scope, lane)) WITHOUT ROWID;
        """,
        "ALTER TABLE outbox ADD COLUMN node_key_id BLOB",
        """
        ALTER TABLE outbox ADD COLUMN lane TEXT NOT NULL DEFAULT '';
        ALTER TABLE outbox ADD COLUMN seq INTEGER NOT NULL DEFAULT 0;
        """,
        """
        CREATE TABLE idempotency(
            scope TEXT NOT NULL, key TEXT NOT NULL, envelope_id BLOB NOT NULL, filed INTEGER NOT NULL,
            PRIMARY KEY(scope, key)) WITHOUT ROWID;
        """,
    ]

    /// Opens the database at `url`, creating it and its schema when it is new.
    /// - Throws: for a damaged file, a database from a newer version of this library, or an I/O failure.
    public init(url: URL) throws {
        try self.init(url: url, recoveredFrom: nil)
    }

    /// `seqBase`: when there is no counter yet, every lane starts above it.
    init(url: URL, recoveredFrom: URL?, seqBase: UInt64? = nil) throws {
        let db = try SQLiteDatabase(path: url.path)
        do {
            try SQLiteSchema.configure(db, steps: Self.steps)
            if let seqBase {
                try db.run(
                    "INSERT INTO seqs(scope, lane, last_seq) SELECT '', '', ? WHERE NOT EXISTS(SELECT 1 FROM seqs)",
                    [.seq(seqBase)])
            }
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

    public func put(_ entry: OutboxEntry) throws {
        try db.run(
            """
            INSERT OR REPLACE INTO outbox(
                scope, envelope_id, node, subject, payload, deadline, once, last_sent, attempts, interval, node_key_id,
                lane, seq)
            VALUES(?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
            """,
            [
                .text(entry.scope), .blob(entry.envelopeID), .text(entry.node), .text(entry.subject),
                .blob(entry.payload), .int(entry.deadline), .int(entry.once ? 1 : 0), .int(entry.lastSent),
                .int(Int64(entry.attempts)), .int(entry.interval), .blob(entry.nodeKeyID),
                .text(entry.slot?.lane ?? ""), .seq(entry.slot?.seq ?? 0),
            ])
    }

    public func entry(scope: String, envelopeID: Data) throws -> OutboxEntry? {
        try Self.find(db, scope: scope, envelopeID: envelopeID)
    }

    public func markSent(
        scope: String, envelopeID: Data, lastSent: Int64, schedule: OutboxSchedule, attemptsDelta: Int
    ) throws -> Bool {
        try db.transaction {
            guard let current = try Self.find(db, scope: scope, envelopeID: envelopeID) else {
                return false
            }
            let next = current.marked(lastSent: lastSent, schedule: schedule, attemptsDelta: attemptsDelta)
            try db.run(
                "UPDATE outbox SET last_sent = ?, attempts = ?, interval = ? WHERE scope = ? AND envelope_id = ?",
                [
                    .int(next.lastSent), .int(Int64(next.attempts)), .int(next.interval), .text(scope),
                    .blob(envelopeID),
                ])
            return true
        }
    }

    public func remove(scope: String, envelopeID: Data) throws -> OutboxEntry? {
        try db.transaction { try removeEntry(scope: scope, envelopeID: envelopeID) }
    }

    /// `remove` inside a transaction the caller holds.
    func removeEntry(scope: String, envelopeID: Data) throws -> OutboxEntry? {
        guard let current = try Self.find(db, scope: scope, envelopeID: envelopeID) else {
            return nil
        }
        try db.run("DELETE FROM outbox WHERE scope = ? AND envelope_id = ?", [.text(scope), .blob(envelopeID)])
        return current
    }

    public func entries(scope: String) throws -> [OutboxEntry] {
        try db.query(
            "SELECT \(Self.columns) FROM outbox WHERE scope = ? ORDER BY last_sent, envelope_id", [.text(scope)],
            Self.entry(from:))
    }

    public func nextSeq(scope: String, lane: String) throws -> UInt64 {
        try db.transaction {
            // A lane without a row of its own starts at the base row's value, which only a recovery writes.
            let last = try db.query(
                """
                SELECT last_seq FROM seqs WHERE (scope = ? AND lane = ?) OR (scope = '' AND lane = '')
                ORDER BY scope DESC LIMIT 1
                """, [.text(scope), .text(lane)]
            ) { $0.seq(0) }.first ?? 0
            try db.run(
                "INSERT OR REPLACE INTO seqs(scope, lane, last_seq) VALUES(?, ?, ?)",
                [.text(scope), .text(lane), .seq(last + 1)])
            return last + 1
        }
    }

    private static let columns = """
        scope, envelope_id, node, subject, payload, deadline, once, last_sent, attempts, interval, node_key_id, lane, seq
        """

    private static func find(_ db: SQLiteDatabase, scope: String, envelopeID: Data) throws -> OutboxEntry? {
        try db.query(
            "SELECT \(columns) FROM outbox WHERE scope = ? AND envelope_id = ?", [.text(scope), .blob(envelopeID)],
            entry(from:)
        ).first
    }

    private static func entry(from row: SQLiteStatement) -> OutboxEntry {
        let nodeKeyID = row.blob(10)  // empty for NULL
        var entry = OutboxEntry(
            scope: row.text(0), envelopeID: row.blob(1), node: row.text(2),
            nodeKeyID: nodeKeyID.isEmpty ? nil : nodeKeyID, subject: row.text(3), payload: row.blob(4),
            deadline: row.int(5), once: row.int(6) != 0, lastSent: row.int(7),
            attempts: Int(row.int(8)), interval: row.int(9))
        let lane = row.text(11)
        entry.slot = lane.isEmpty ? nil : LaneSlot(lane: lane, seq: row.seq(12))
        return entry
    }
}
