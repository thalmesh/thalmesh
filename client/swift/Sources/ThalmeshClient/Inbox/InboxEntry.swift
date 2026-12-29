import Foundation

/// An envelope the receiver has filed: the verified Body bytes plus what the hand-over needs.
public struct InboxEntry: Equatable, Sendable {
    /// The dedup key, `<scope>.<node>.<lowercase hex envelope_id>`.
    public let key: String
    /// The lane the envelope arrived on.
    public let lane: LaneKey
    /// 0 on an unordered lane.
    public let seq: UInt64
    /// When the receiver filed it, unix ms.
    public let filedAt: Int64
    /// The exact bytes the sender signed.
    public let body: Data
    /// The key id (16 bytes) of the identity key that signed the Body.
    public let signer: Data

    /// Creates an entry.
    /// - Parameters:
    ///   - key: the dedup key, `<scope>.<node>.<lowercase hex envelope_id>`.
    ///   - lane: the lane the envelope arrived on.
    ///   - seq: its seq on that lane; 0 on an unordered lane.
    ///   - filedAt: when it was filed, unix ms.
    ///   - body: the exact bytes the sender signed.
    ///   - signer: the 16-byte key id of the signing identity key.
    public init(key: String, lane: LaneKey, seq: UInt64, filedAt: Int64, body: Data, signer: Data) {
        self.key = key
        self.lane = lane
        self.seq = seq
        self.filedAt = filedAt
        self.body = body
        self.signer = signer
    }

    /// Where this entry sits in the paging order.
    public var cursor: InboxCursor {
        InboxCursor(node: lane.node, lane: lane.lane, seq: seq, key: key)
    }
}
