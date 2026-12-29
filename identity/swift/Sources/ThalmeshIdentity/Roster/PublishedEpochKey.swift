import Foundation
import ThalmeshMessaging

/// A node's current epoch key from a valid EpochKeyRecord.
public struct PublishedEpochKey: Sendable {
    public let nodeID: String
    public let epochKeyID: KeyID
    public let publicKey: Data
    public let createdAtUnixMs: Int64
}
