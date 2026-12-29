import Foundation
import ThalmeshMessaging

/// One queued piece of work of the hand-over. They run one at a time, in order, so a lane's floor is written
/// before its released envelopes are handed over.
enum HandOverStep {
    /// Writes a lane floor and the ranges skipped on the way, at `at`.
    case floor(LaneKey, UInt64, [TMSeqRange], at: Int64)
    /// Hands over an entry that is at hand.
    case handOver(InboxEntry, TMBody, now: Int64)
    /// Reads the entry from the store, then hands it over.
    case load(String, now: Int64)
}
