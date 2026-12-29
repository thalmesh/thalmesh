import Foundation
import ThalmeshMessaging

/// A skipped seq range with the time (unix ms) it was recorded, for `prune`.
struct StampedSeqRange: Equatable {
    var range: TMSeqRange
    var stamp: Int64

    /// Sorts by start and joins ranges that overlap or touch; a joined range takes the later stamp.
    static func merged(_ list: [StampedSeqRange]) -> [StampedSeqRange] {
        var out: [StampedSeqRange] = []
        for next in list.sorted(by: { $0.range.from < $1.range.from }) {
            if let last = out.last, last.range.to == UInt64.max || next.range.from <= last.range.to + 1 {
                out[out.count - 1].range.to = max(last.range.to, next.range.to)
                out[out.count - 1].stamp = max(last.stamp, next.stamp)
            } else {
                out.append(next)
            }
        }
        return out
    }
}
