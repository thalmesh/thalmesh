import Foundation
import os

private let log = Logger(subsystem: "org.thalmesh.client", category: "outbox-store")

extension SQLiteOutboxStore {
    /// Opens the database at `url`; when the file is damaged or not a database, moves it (with its `-wal` and
    /// `-shm`) to `<name>.corrupt-<unix ms>`, logs a fault and opens a fresh one. `recoveredFrom` then names
    /// the moved file. The same policy, and the same caveat about other processes, as
    /// `SQLiteInboxStore.openRecovering`.
    ///
    /// A recovery loses what the damaged file held: the messages not yet acked are never resent, and so are the
    /// seq counters. A receiver drops a seq at or below the last one it saw on a lane, so the new counters start
    /// at the clock's milliseconds, above any count the lost file can have reached. A receiver takes that jump
    /// for a gap, so the first message of each lane waits there for the gap wait (60 s). Other failures, such as a database from a newer version, are thrown and the
    /// file is left alone.
    public static func openRecovering(
        url: URL,
        clock: @Sendable () -> Date = { Date() }
    ) throws -> SQLiteOutboxStore {
        do {
            return try SQLiteOutboxStore(url: url)
        } catch let error as SQLiteError where error.isCorruption {
            let now = Int64(clock().timeIntervalSince1970 * 1000)
            let moved = try SQLiteFiles.moveAside(url, stamp: now)
            log.fault(
                """
                outbox database damaged (\(error.description, privacy: .public)); \
                moved to \(moved.lastPathComponent, privacy: .public)
                """)
            return try SQLiteOutboxStore(url: url, recoveredFrom: moved, seqBase: UInt64(max(0, now)))
        }
    }
}
