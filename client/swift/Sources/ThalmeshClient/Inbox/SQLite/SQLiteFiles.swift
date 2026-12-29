import Foundation

/// File handling the two SQLite stores share.
enum SQLiteFiles {
    /// Moves the database at `url` (with its `-wal` and `-shm`) to `<name>.corrupt-<stamp>` and returns the new
    /// path of the main file.
    static func moveAside(_ url: URL, stamp: Int64) throws -> URL {
        let target = url.deletingLastPathComponent().appendingPathComponent("\(url.lastPathComponent).corrupt-\(stamp)")
        for suffix in ["", "-wal", "-shm"] {
            let source = URL(fileURLWithPath: url.path + suffix)
            if FileManager.default.fileExists(atPath: source.path) {
                try FileManager.default.moveItem(at: source, to: URL(fileURLWithPath: target.path + suffix))
            }
        }
        return target
    }
}
