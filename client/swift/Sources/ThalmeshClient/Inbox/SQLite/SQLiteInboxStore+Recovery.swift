import Foundation
import os

private let log = Logger(subsystem: "org.thalmesh.client", category: "inbox-store")

extension SQLiteInboxStore {
    /// Opens the database at `url`; when the file is damaged or not a database, moves it (with its `-wal` and
    /// `-shm`) to `<name>.corrupt-<unix ms>`, logs a fault and opens a fresh one. `recoveredFrom` then names
    /// the moved file.
    ///
    /// Moving the file aside assumes no other process has it open: a second process (such as an app extension
    /// sharing the folder) would keep writing to the moved file. No exclusive lock is taken, because SQLite
    /// has no portable way to hold one across the move; callers that share the folder must coordinate.
    ///
    /// A recovery loses what the damaged file held: Bodies not yet handed over, the dedup window (envelopes
    /// resent within it are delivered again) and the lane floors (lanes restart from zero). Other failures,
    /// such as a database from a newer version, are thrown and the file is left alone.
    public static func openRecovering(
        url: URL,
        clock: @Sendable () -> Date = { Date() }
    ) throws -> SQLiteInboxStore {
        do {
            return try SQLiteInboxStore(url: url)
        } catch let error as SQLiteError where error.isCorruption {
            let moved = try SQLiteFiles.moveAside(url, stamp: Int64(clock().timeIntervalSince1970 * 1000))
            log.fault(
                """
                inbox database damaged (\(error.description, privacy: .public)); \
                moved to \(moved.lastPathComponent, privacy: .public)
                """)
            return try SQLiteInboxStore(url: url, recoveredFrom: moved)
        }
    }
}
