import Foundation
import ThalmeshMessaging

/// The in-memory state of one ordered lane.
struct Lane {
    var tracker: TMLaneTracker
    /// Filed envelopes waiting for an earlier seq.
    var waiting: [UInt64: WaitingEnvelope] = [:]
    /// Seqs of expired envelopes that were offered so the lane does not wait for them.
    var usedUp: Set<UInt64> = []

    init(floor: UInt64) {
        tracker = TMLaneTracker(floor: floor)
    }

    var floor: UInt64 {
        tracker.floor
    }

    /// Nothing waits, so the lane can leave memory and be rebuilt from its floor.
    var isIdle: Bool {
        waiting.isEmpty && usedUp.isEmpty
    }

    /// Whether the seq is waiting or used up already.
    func holds(_ seq: UInt64) -> Bool {
        waiting[seq] != nil || usedUp.contains(seq)
    }

    /// The seq right after the floor is always taken, because it frees whatever waits behind it. Anything else
    /// needs a free place.
    func hasRoom(for seq: UInt64) -> Bool {
        seq == floor + 1 || waiting.count + usedUp.count < ReceiverLimits.maxWaitingPerLane
    }
}
