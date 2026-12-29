import Foundation
import ThalmeshMessaging

/// Lane bookkeeping: which lanes are in memory, what their senders hold, and how released seqs leave them.
extension Receiver {
    // MARK: pins and eviction

    /// Marks a lane as busy while a receive is suspended on it (for example inside a store call). A pinned
    /// lane still counts toward the sender's lane cap after it leaves memory, and its floor memo is kept.
    func pin(_ key: LaneKey) {
        pins[key, default: 0] += 1
    }

    func unpin(_ key: LaneKey) {
        let left = (pins[key] ?? 1) - 1
        pins[key] = left > 0 ? left : nil
        evictIfIdle(key)
    }

    /// Drops a lane from memory once nothing waits in it. Its floor stays in `floorMemos` until it is written
    /// and no pin holds the lane.
    func evictIfIdle(_ key: LaneKey) {
        if lanes[key]?.isIdle == true {
            lanes[key] = nil
        }
    }

    /// Makes sure `key` (already pinned by the caller) is in memory, reading its floor when it is not. Returns
    /// why it could not: the sender has too many lanes, or the floor could not be read.
    func admitLane(_ key: LaneKey) async -> DropReason? {
        if lanes[key] != nil {
            return nil
        }
        guard laneKeysInUse(of: key.node).count <= ReceiverLimits.maxLanesPerSender else {
            count("lanes.full")
            return .lanes
        }
        let stored: UInt64
        do {
            stored = try await store.laneFloor(key)
        } catch {
            count("store.failed")
            return .store
        }
        if lanes[key] == nil {
            lanes[key] = Lane(floor: max(stored, floorMemos[key]?.value ?? 0))
        }
        return nil
    }

    /// Puts a lane that was evicted during a suspension back in memory. It starts at the higher of `floor` (what
    /// it had when the receive began) and the memo (what other receives advanced it to while this one waited).
    func reloadLane(_ key: LaneKey, floor: UInt64) {
        if lanes[key] == nil {
            lanes[key] = Lane(floor: max(floor, floorMemos[key]?.value ?? 0))
        }
    }

    private func laneKeysInUse(of node: String) -> Set<LaneKey> {
        Set(lanes.keys.filter { $0.node == node }).union(pins.keys.filter { $0.node == node })
    }

    // MARK: what a sender holds

    func addHeld(_ node: String, bytes: Int) {
        held[node, default: HeldTotal()].bytes += bytes
        held[node, default: HeldTotal()].count += 1
    }

    func removeHeld(_ node: String, bytes: Int) {
        guard var total = held[node] else {
            return
        }
        total.bytes -= bytes
        total.count -= 1
        held[node] = total.count > 0 ? total : nil
    }

    /// Whether the sender holds strictly more than its quota; the incoming Body is already counted.
    func isOverQuota(_ node: String) -> Bool {
        let total = held[node] ?? HeldTotal()
        return total.bytes > quota.bytes || total.count > quota.count
    }

    // MARK: releasing seqs

    /// Queues what a lane result asks for: the new floor with its skipped ranges, then a load per released seq.
    /// Returns the seqs released.
    @discardableResult
    func release(_ result: TMLaneResult, lane key: LaneKey, now: Int64) -> Set<UInt64> {
        guard !result.deliver.isEmpty || !result.skip.isEmpty, lanes[key] != nil else {
            return []
        }
        let floor = lanes[key]!.floor
        floorMemos[key] = FloorMemo(value: floor, written: false)
        outgoing.append(.floor(key, floor, result.skip, at: now))
        for seq in result.deliver {
            if let waiting = lanes[key]!.waiting.removeValue(forKey: seq) {
                removeHeld(key.node, bytes: waiting.bytes)
                outgoing.append(.load(waiting.key, now: now))
            } else {
                lanes[key]!.usedUp.remove(seq)
            }
        }
        return Set(result.deliver)
    }

    /// An expired ordered envelope is refused, but its seq is still used, so the lane does not wait for it.
    ///
    /// The seq is offered to the lane tracker with a deadline of `Int64.max`, so it never times out on its own:
    /// it is not dropped for age and stays in `usedUp` until the lane releases it. That costs the sender's own lane: each used-up seq counts against `maxWaitingPerLane` like a waiting
    /// envelope, so a sender that keeps sending expired envelopes with gaps can fill only its own lane. The seq
    /// is not used up when the lane cannot be admitted (lane cap or store failure), already holds it, or is full.
    func useUpSeq(_ body: TMBody, now: Int64) async {
        let key = LaneKey(scope: scope, node: body.node, lane: body.lane)
        guard body.seq != 0 else {
            return
        }
        pin(key)
        defer { unpin(key) }
        guard await admitLane(key) == nil, let lane = lanes[key], !lane.holds(body.seq), lane.hasRoom(for: body.seq) else {
            return
        }
        let result = lanes[key]!.tracker.offer(seq: body.seq, deadline: Int64.max, now: now)
        if result.reject == nil {
            lanes[key]!.usedUp.insert(body.seq)
            release(result, lane: key, now: now)
            await drain()
        }
    }
}
