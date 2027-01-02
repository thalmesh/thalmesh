import Foundation
import ThalmeshMessaging

/// Filing of envelopes on unordered and ordered lanes.
extension Receiver {
    func receiveUnordered(_ filed: FiledBody) async -> ReceiveOutcome {
        guard inflight.insert(filed.key).inserted else {
            return .dropped(.inflight)
        }
        defer { inflight.remove(filed.key) }
        let isNew: Bool
        do {
            isNew = try await store.file(filed.entry)
        } catch {
            count("store.failed")
            return .dropped(.store)
        }
        guard isNew else {
            return outcome(.duplicate, for: filed.body)
        }
        outgoing.append(.handOver(filed.entry, filed.body, now: filed.now))
        await drain()
        return outcome(filed.isKnownKind ? .delivered : .unknownKind, for: filed.body)
    }

    /// The ordered path. While it runs the envelope counts as in flight (its key and its Body against the
    /// sender's quota) and its lane is pinned, so races with other receives see it.
    func receiveOrdered(_ filed: FiledBody) async -> ReceiveOutcome {
        guard inflight.insert(filed.key).inserted else {
            return .dropped(.inflight)
        }
        let size = filed.opened.bodyBytes.count
        addHeld(filed.body.node, bytes: size)
        pin(filed.lane)
        let result = await fileOrdered(filed, size: size)
        unpin(filed.lane)
        inflight.remove(filed.key)
        return result
    }

    /// Everything of the ordered path between pinning and unpinning. Every refusal gives back the Body's place
    /// in the quota; an accepted Body keeps it as a waiting entry until it is released.
    private func fileOrdered(_ filed: FiledBody, size: Int) async -> ReceiveOutcome {
        let body = filed.body
        if let reason = await admitLane(filed.lane) {
            return refuse(reason, body, size: size)
        }
        let floor = lanes[filed.lane]!.floor
        if lanes[filed.lane]!.waiting[body.seq]?.key == filed.key {
            return repeated(body, size: size)
        }
        if let reason = verdict(filed) {
            return refuse(reason, body, size: size)
        }
        let isNew: Bool
        do {
            isNew = try await store.file(filed.entry)
        } catch {
            count("store.failed")
            return refuse(.store, body, size: size)
        }
        guard isNew else {
            return repeated(body, size: size)
        }
        // The lane may have moved, or left memory, while the store was busy: look again before taking the seq.
        reloadLane(filed.lane, floor: floor)
        if let reason = verdict(filed) {
            await unfile(filed.key)
            return refuse(reason, body, size: size)
        }
        return await hold(filed, size: size)
    }

    private func refuse(_ reason: DropReason, _ body: TMBody, size: Int) -> ReceiveOutcome {
        removeHeld(body.node, bytes: size)
        return .dropped(reason)
    }

    private func repeated(_ body: TMBody, size: Int) -> ReceiveOutcome {
        removeHeld(body.node, bytes: size)
        return outcome(.duplicate, for: body)
    }

    /// The rules that depend on the lane: seq 0, below the floor, already waiting, no room, over quota.
    private func verdict(_ filed: FiledBody) -> DropReason? {
        let seq = filed.body.seq
        let lane = lanes[filed.lane]!
        if seq == 0 {
            return .noSeq
        }
        if seq <= lane.floor {
            return .belowFloor
        }
        if lane.holds(seq) {
            return .duplicate
        }
        if !lane.hasRoom(for: seq) {
            return .waiting
        }
        if seq != lane.floor + 1, isOverQuota(filed.body.node) {
            count("quota.full")
            return .quota
        }
        return nil
    }

    /// Offers the filed envelope to its lane and queues what that releases.
    private func hold(_ filed: FiledBody, size: Int) async -> ReceiveOutcome {
        let body = filed.body
        let deadline = TMReceiverRules.deadline(sentAt: body.sentAtUnixMs, expiresAt: body.expiresAtUnixMs)
        let result = lanes[filed.lane]!.tracker.offer(seq: body.seq, deadline: deadline, now: filed.now)
        if result.reject != nil {
            await unfile(filed.key)
            removeHeld(body.node, bytes: size)
            return .dropped(.duplicate)
        }
        lanes[filed.lane]!.waiting[body.seq] = WaitingEnvelope(key: filed.key, bytes: size, deadline: deadline)
        let released = release(result, lane: filed.lane, now: filed.now)
        await drain()
        guard released.contains(body.seq) else {
            return outcome(.held, for: body)
        }
        return outcome(filed.isKnownKind ? .delivered : .unknownKind, for: body)
    }

    private func unfile(_ key: String) async {
        do {
            try await store.unfile(key)
        } catch {
            count("store.failed")
        }
    }
}
