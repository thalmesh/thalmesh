import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

/// The hand-over queue: lane floors are written, released entries are loaded, re-checked and delivered.
extension Receiver {
    /// Works through the queued steps, one after the other. If a drain is already going, this call returns at
    /// once and that drain picks up whatever was queued meanwhile, so steps never run side by side.
    func drain() async {
        guard !draining else {
            return
        }
        draining = true
        while !outgoing.isEmpty {
            await run(outgoing.removeFirst())
        }
        draining = false
        forgetWrittenFloors()
    }

    private func run(_ step: HandOverStep) async {
        switch step {
        case .floor(let lane, let floor, let skipped, let at):
            await writeFloor(lane, floor, skipped, at: at)
        case .handOver(let entry, let body, let now):
            await handOver(entry, body, now: now)
        case .load(let key, let now):
            await load(key, now: now)
        }
    }

    /// A failed write is counted and not retried: the memo of the floor is marked, and `forgetWrittenFloors`
    /// drops it once the lane is out of memory and unpinned. The lane then comes back at the floor the store
    /// has, which can be lower; what was already delivered is still known by its settled marker, and a seq
    /// that follows waits for the gap timer instead of being lost.
    private func writeFloor(_ lane: LaneKey, _ floor: UInt64, _ skipped: [TMSeqRange], at: Int64) async {
        do {
            try await store.setLaneFloor(lane, floor: floor, skipped: skipped, at: at)
            if floorMemos[lane]?.value == floor {
                floorMemos[lane]?.written = true
            }
        } catch {
            count("store.failed")
            if floorMemos[lane]?.value == floor {
                floorMemos[lane]?.failed = true
            }
        }
    }

    /// A released entry that is not at hand is read back from the store. A read error leaves it unsettled, so
    /// the next restore tries again.
    private func load(_ key: String, now: Int64) async {
        let entry: InboxEntry?
        do {
            entry = try await store.entry(key)
        } catch {
            count("load.failed")
            return
        }
        guard let entry else {
            count("load.missing")
            return
        }
        guard let body = try? TMBody(serializedBytes: entry.body) else {
            await settle(key, at: now)
            return
        }
        await handOver(entry, body, now: now)
    }

    /// Delivers one entry after checking it once more, since time has passed since it was filed: it may have
    /// expired in the meantime, or its signer may have been revoked. Only a kind this version knows reaches the
    /// app. The entry is settled whichever way the checks go.
    ///
    /// `now` is the clock of the call that queued the step (the receive, tick or restore that released the
    /// entry), not the time the drain reaches it, so the expiry check and the settle time both use it.
    private func handOver(_ entry: InboxEntry, _ body: TMBody, now: Int64) async {
        if TMReceiverRules.expired(sentAt: body.sentAtUnixMs, expiresAt: body.expiresAtUnixMs, now: now) {
            count("released.expired")
        } else if !isSignerValid(entry.signer, node: body.node) {
            count("released.revoked")
        } else if TMKinds.all.contains(body.kind) {
            do {
                try await sink.deliver(Delivery(scope: scope, body: body, signerNode: body.node))
            } catch {
                // Left unsettled, like a body that could not be loaded: the next restore hands it over again.
                count("deliver.failed")
                return
            }
        }
        await settle(entry.key, at: now)
    }

    private func isSignerValid(_ signer: Data, node: String) -> Bool {
        guard let id = KeyID(bytes: signer), let view = roster.byKeyID(id) else {
            return false
        }
        return view.record.nodeID == node
    }

    func settle(_ key: String, at now: Int64) async {
        do {
            try await store.settle(key, at: now)
        } catch {
            count("store.failed")
        }
    }

    /// Forgets floors once the queue is empty and no drain runs, for lanes no receive has pinned: floors the
    /// store has, and floors whose write failed once their lane has left memory.
    func forgetWrittenFloors() {
        guard outgoing.isEmpty, !draining else {
            return
        }
        for (lane, memo) in floorMemos where pins[lane] == nil {
            if memo.written || (memo.failed && lanes[lane] == nil) {
                floorMemos[lane] = nil
            }
        }
    }
}
