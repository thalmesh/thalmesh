import Foundation
import ThalmeshMessaging

extension Receiver {
    /// The periodic work: gaps whose wait is over are given up, what that releases is handed over, written
    /// floors are forgotten, and the store is pruned (at most once an hour) of everything older than the seen
    /// window. Call it about every second while the app runs.
    public func tick(now: Int64) async {
        guard await ensureRestored(now: now) else {
            return
        }
        for key in Array(lanes.keys) where isLinked(now: now) {
            let result = lanes[key]!.tracker.tick(now: now)
            release(result, lane: key, now: now)
            evictIfIdle(key)
        }
        await drain()
        await pruneIfDue(now: now)
    }

    private func pruneIfDue(now: Int64) async {
        if let last = lastPrune, now - last < ReceiverLimits.pruneIntervalMs {
            return
        }
        lastPrune = now
        do {
            try await store.prune(before: now - TMReceiverRules.seenWindowMs)
        } catch {
            count("store.failed")
        }
    }
}
