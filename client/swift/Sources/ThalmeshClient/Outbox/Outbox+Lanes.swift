import Foundation

/// Lane order on the way out. A receiver waits a short while for a missing seq, then skips it and drops it when it
/// comes, so a lane must not pass a line that no hub has yet. Entries without a lane slot (unordered ones, and
/// what an older version or a store that does not keep the slot gives back) are published as they come.
extension Outbox {
    /// Publishes `entry` for the first time, after the lines of its lane that no hub has yet; it stays filed when
    /// one of them is not taken now. A once message that has to stay filed is not sent: it is published a single
    /// time, in its turn, or not at all.
    func publishAfterItsLane(_ entry: OutboxEntry, now: Int64) async throws {
        guard let slot = entry.slot else {
            try await publish(entry, schedule: .restart(Self.firstInterval), now: now)
            return
        }
        let ahead = try await store.entries(scope: scope).filter {
            $0.node == entry.node && $0.slot?.lane == slot.lane && ($0.slot?.seq ?? 0) <= slot.seq
        }
        try await publishInLaneOrder(ahead, now: now) {
            $0.envelopeID == entry.envelopeID || isUnsent($0, now: now) ? .restart(Self.firstInterval) : nil
        }
    }

    /// Publishes those of `entries` that `schedule` names, each lane in seq order: behind a line that no hub has
    /// yet and that is not published now, or whose publish just failed, the lane waits. Lines that waited for one
    /// that went through now follow it at once.
    func publishInLaneOrder(
        _ entries: [OutboxEntry], now: Int64, schedule: (OutboxEntry) -> OutboxSchedule?
    ) async throws {
        var held: Set<[String]> = []
        var opened: Set<[String]> = []
        for entry in entries.sorted(by: { ($0.slot?.seq ?? 0) < ($1.slot?.seq ?? 0) }) {
            let lane = entry.slot.map { [entry.node, $0.lane] }
            if let lane, held.contains(lane) {
                continue
            }
            let unsent = isUnsent(entry, now: now)
            var due = schedule(entry)
            if due == nil, unsent, let lane, opened.contains(lane) {
                due = .restart(Self.firstInterval)
            }
            var taken = false
            if let due {
                taken = try await publish(entry, schedule: due, now: now)
            }
            if let lane, !entry.once, !taken, due != nil || unsent {
                held.insert(lane)
            } else if let lane, unsent, taken {
                opened.insert(lane)
            }
        }
    }

    /// A line that may still go out and that no hub has confirmed.
    func isUnsent(_ entry: OutboxEntry, now: Int64) -> Bool {
        entry.attempts == 0 && !entry.once && isLive(entry, now: now)
    }
}
