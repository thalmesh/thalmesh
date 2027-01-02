import Foundation

extension SQLiteOutboxStore: KeyedOutboxStore {
    func envelopeID(scope: String, key: String, since: Int64) throws -> Data? {
        try db.query(
            "SELECT envelope_id FROM idempotency WHERE scope = ? AND key = ? AND filed > ?",
            [.text(scope), .text(key), .int(since)]
        ) { $0.blob(0) }.first
    }

    func put(_ entry: OutboxEntry, key: String, filed: Int64, forgettingBefore since: Int64) throws {
        try db.transaction {
            try put(entry)
            try db.run("DELETE FROM idempotency WHERE filed <= ?", [.int(since)])
            try db.run(
                "INSERT OR REPLACE INTO idempotency(scope, key, envelope_id, filed) VALUES(?, ?, ?, ?)",
                [.text(entry.scope), .text(key), .blob(entry.envelopeID), .int(filed)])
        }
    }

    func removeDropped(scope: String, envelopeID: Data) throws -> OutboxEntry? {
        try db.transaction {
            try db.run(
                "DELETE FROM idempotency WHERE scope = ? AND envelope_id = ?", [.text(scope), .blob(envelopeID)])
            return try removeEntry(scope: scope, envelopeID: envelopeID)
        }
    }
}
