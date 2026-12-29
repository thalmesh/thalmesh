import Foundation

/// One ordered lane: the messages of one sender node on one lane name, within one scope.
///
/// A scope is one paired group of devices. A node is one device (or agent) in it that sends. A lane is a
/// named sequence that node numbers from 1, so the receiver can hand its messages over in order. All three
/// are ASCII tokens.
public struct LaneKey: Hashable, Sendable {
    /// The scope's id.
    public let scope: String
    /// The sending node's token.
    public let node: String
    /// The lane name chosen by the sender.
    public let lane: String

    /// Creates the key of one lane.
    public init(scope: String, node: String, lane: String) {
        self.scope = scope
        self.node = node
        self.lane = lane
    }
}
