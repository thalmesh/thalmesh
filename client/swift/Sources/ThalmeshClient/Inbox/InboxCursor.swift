import Foundation

/// A position in the order `InboxStore.unsettled` pages in: node, lane, seq, key. Strings compare byte-wise
/// (UTF-8), which is also what a durable store with a binary collation does.
public struct InboxCursor: Comparable, Sendable {
    /// The sender node's token.
    public let node: String
    /// The lane name.
    public let lane: String
    /// The seq on the lane; 0 on an unordered lane.
    public let seq: UInt64
    /// The entry's dedup key; it breaks ties between entries with the same seq.
    public let key: String

    /// Creates a cursor from its four parts.
    public init(node: String, lane: String, seq: UInt64, key: String) {
        self.node = node
        self.lane = lane
        self.seq = seq
        self.key = key
    }

    public static func < (a: InboxCursor, b: InboxCursor) -> Bool {
        if a.node != b.node {
            return a.node.utf8.lexicographicallyPrecedes(b.node.utf8)
        }
        if a.lane != b.lane {
            return a.lane.utf8.lexicographicallyPrecedes(b.lane.utf8)
        }
        if a.seq != b.seq {
            return a.seq < b.seq
        }
        return a.key.utf8.lexicographicallyPrecedes(b.key.utf8)
    }
}
