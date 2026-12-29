import Foundation
import ThalmeshMessaging

/// Where the app keeps its epoch keys (the Keychain or files; the library
/// does not choose). Every write must be durable before it returns.
public protocol EpochKeyStore {
    /// Every readable key. A key that cannot be read is left out and
    /// reported in `unreadable`, so rotation and the deletion of the other
    /// keys go on.
    func list() throws -> (keys: [EpochKey], unreadable: [any Error])
    /// Stores the key, durably, before anything publishes it.
    func save(_ key: EpochKey) throws
    /// Records when the key's successor was published.
    func markSuperseded(_ id: KeyID, atUnixMs: Int64) throws
    /// Removes the key and its metadata.
    func delete(_ id: KeyID) throws
}
