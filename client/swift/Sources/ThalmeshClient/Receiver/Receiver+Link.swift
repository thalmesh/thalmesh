import Foundation
import ThalmeshMessaging

/// The gap wait counts only while the receiver is awake and hears a hub. A pause in hearing one (a sleep, a lost
/// link) starts every wait anew, so the missing mail can still arrive. A receiver that is never told about a hub
/// counts the wait from arrival.
extension Receiver {
    /// Longer than a pull takes: its wait for mail and its time limit.
    static let linkLapseMs: Int64 = 30_000

    /// A hub answered a pull. Call before the pulled mail is handed to `receive`.
    func linked(now: Int64) async {
        let lapsed = !isLinked(now: now)
        lastLinked = now
        if lapsed || firstLink {
            firstLink = false
            restartGapWaits(now: now)
            await drain()
        }
    }

    func isLinked(now: Int64) -> Bool {
        lastLinked.map { (now - $0).magnitude <= Self.linkLapseMs.magnitude } ?? true
    }

    private func restartGapWaits(now: Int64) {
        for key in Array(lanes.keys) {
            for result in lanes[key]!.restartWaits(now: now) {
                release(result, lane: key, now: now)
            }
        }
    }
}
