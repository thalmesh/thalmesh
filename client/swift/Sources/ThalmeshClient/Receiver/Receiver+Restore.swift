import Foundation
import ThalmeshMessaging

/// Putting the inbox back after a restart: unsettled entries are paged out of the store and handed over or
/// put back in their lanes.
extension Receiver {
    /// Restores the inbox now instead of on the first receive or tick. Safe to call again; a failed restore
    /// resumes where it stopped.
    public func restore(now: Int64) async {
        _ = await ensureRestored(now: now)
    }

    /// Runs the restore once however many callers ask; the others wait for the same task.
    func ensureRestored(now: Int64) async -> Bool {
        if restored {
            return true
        }
        if restoreTask == nil {
            restoreTask = Task { await self.runRestore(now: now) }
        }
        await restoreTask?.value
        return restored
    }

    private func runRestore(now: Int64) async {
        defer { restoreTask = nil }
        do {
            while true {
                let page = try await store.unsettled(scope: scope, after: restoreCursor, limit: quota.restorePage)
                guard !page.isEmpty else {
                    break
                }
                for entry in page {
                    try await replay(entry, now: now)
                    restoreCursor = entry.cursor
                }
                await drain()
            }
        } catch {
            count("restore.failed")
            return
        }
        restored = true
        forgetWrittenFloors()
    }

    /// Puts one stored entry back in play after a restart. The lane cap and the quota do not apply, because
    /// the receiver accepted this envelope in an earlier life. Ordered entries are tracked by key alone, so
    /// memory never holds more than one page of Bodies.
    private func replay(_ entry: InboxEntry, now: Int64) async throws {
        guard let body = try? TMBody(serializedBytes: entry.body) else {
            await settle(entry.key, at: now)
            return
        }
        guard !body.unordered else {
            outgoing.append(.handOver(entry, body, now: now))
            return
        }
        pin(entry.lane)
        defer { unpin(entry.lane) }
        try await admitReplayLane(entry.lane)
        let floor = lanes[entry.lane]!.floor
        if entry.seq <= floor {
            outgoing.append(.load(entry.key, now: now))
            return
        }
        let deadline = TMReceiverRules.deadline(sentAt: body.sentAtUnixMs, expiresAt: body.expiresAtUnixMs)
        let result = lanes[entry.lane]!.tracker.offer(seq: entry.seq, deadline: deadline, now: now)
        guard result.reject == nil else {
            await settle(entry.key, at: now)
            return
        }
        lanes[entry.lane]!.waiting[entry.seq] = WaitingEnvelope(key: entry.key, bytes: entry.body.count, deadline: deadline)
        addHeld(entry.lane.node, bytes: entry.body.count)
        release(result, lane: entry.lane, now: now)
    }

    /// Like `admitLane` without the cap; a floor that cannot be read stops the restore.
    private func admitReplayLane(_ key: LaneKey) async throws {
        if lanes[key] == nil {
            reloadLane(key, floor: try await store.laneFloor(key))
        }
    }
}
