import Foundation

/// Where the inbox database lives and how its folder is prepared.
public enum InboxStoreLocation {
    /// The file name of the database inside its folder.
    public static let fileName = "inbox.sqlite"

    /// The file name of the outbox database, next to the inbox one.
    public static let outboxFileName = "outbox.sqlite"

    /// The default folder: `Thalmesh` inside the Application Support folder.
    public static func defaultDirectory() throws -> URL {
        try FileManager.default
            .url(for: .applicationSupportDirectory, in: .userDomainMask, appropriateFor: nil, create: true)
            .appendingPathComponent("Thalmesh", isDirectory: true)
    }

    /// Creates the folder if needed, keeps it out of backups, and returns the database file inside it. On iOS
    /// the folder is readable once the device was unlocked after boot (`completeUntilFirstUserAuthentication`).
    public static func prepare(directory: URL) throws -> URL {
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        var folder = directory
        var values = URLResourceValues()
        values.isExcludedFromBackup = true
        try folder.setResourceValues(values)
        try protect(directory.path)
        return directory.appendingPathComponent(fileName)
    }

    /// Opens the store in `directory` (default: `defaultDirectory()`), recovering from a damaged file (see
    /// `SQLiteInboxStore.openRecovering`), and on iOS protects the database and its `-wal` and `-shm`.
    public static func open(directory: URL? = nil) throws -> SQLiteInboxStore {
        let file = try prepare(directory: directory ?? defaultDirectory())
        let store = try SQLiteInboxStore.openRecovering(url: file)
        for suffix in ["", "-wal", "-shm"] where FileManager.default.fileExists(atPath: file.path + suffix) {
            try protect(file.path + suffix)
        }
        return store
    }

    /// Opens the outbox store in `directory` (default: `defaultDirectory()`) like `open(directory:)` does the
    /// inbox store: it recovers from a damaged file (see `SQLiteOutboxStore.openRecovering`) and protects the
    /// files on iOS.
    public static func openOutbox(directory: URL? = nil) throws -> SQLiteOutboxStore {
        let folder = try directory ?? defaultDirectory()
        _ = try prepare(directory: folder)
        let file = folder.appendingPathComponent(outboxFileName)
        let store = try SQLiteOutboxStore.openRecovering(url: file)
        for suffix in ["", "-wal", "-shm"] where FileManager.default.fileExists(atPath: file.path + suffix) {
            try protect(file.path + suffix)
        }
        return store
    }

    private static func protect(_ path: String) throws {
        #if os(iOS)
            try FileManager.default.setAttributes(
                [.protectionKey: FileProtectionType.completeUntilFirstUserAuthentication], ofItemAtPath: path)
        #endif
    }
}
