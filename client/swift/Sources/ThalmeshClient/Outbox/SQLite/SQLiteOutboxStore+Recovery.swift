import Foundation
import os

private let log = Logger(subsystem: "org.thalmesh.client", category: "outbox-store")

extension SQLiteOutboxStore {
    /// Opens the database at `url`; when the file is damaged or not a database, moves it (with its `-wal` and
    /// `-shm`) to `<name>.corrupt-<unix ms>`, logs a fault and opens a fresh one. `recoveredFrom` then names
    /// the moved file. The same policy, and the same caveat about other processes, as
    /// `SQLiteInboxStore.openRecovering`.
    ///
    /// A recovery loses what the damaged file held: the messages not yet acked are never resent, and the seq
    /// counters restart at 1. Other failures, such as a database from a newer version, are thrown and the
    /// file is left alone.
    public static func openRecovering(
        url: URL,
        clock: @Sendable () -> Date = { Date() }
    ) throws -> SQLiteOutboxStore {
        do {
            return try SQLiteOutboxStore(url: url)
        } catch let error as SQLiteError where error.isCorruption {
            let moved = try SQLiteFiles.moveAside(url, stamp: Int64(clock().timeIntervalSince1970 * 1000))
            log.fault(
                """
                outbox database damaged (\(error.description, privacy: .public)); \
                moved to \(moved.lastPathComponent, privacy: .public)
                """)
            return try SQLiteOutboxStore(url: url, recoveredFrom: moved)
        }
    }
}
