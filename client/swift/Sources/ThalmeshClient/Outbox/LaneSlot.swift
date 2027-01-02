/// An ordered message's place in its lane.
struct LaneSlot: Equatable, Sendable {
    let lane: String
    let seq: UInt64
}
