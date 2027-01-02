import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

extension Outbox {
    /// Drops what has expired or whose node was revoked, and republishes what is due: the same bytes, the wait
    /// doubling from 10 minutes up to 6 hours. Once messages are never resent. An entry whose node is missing
    /// from the roster without a revocation waits: two records can conflict for a moment, or the admin that
    /// signed the node was revoked and another has yet to sign it again. A store error stops the pass; the next
    /// call carries on.
    public func resendDue(now: Int64) async throws {
        var live: [OutboxEntry] = []
        for entry in try await store.entries(scope: scope) {
            if let counter = dropReason(entry, now: now) {
                try await drop(entry, counter: counter)
            } else if roster.node(entry.node) != nil {
                live.append(entry)
            }
        }
        try await publishInLaneOrder(live, now: now) { entry in
            !entry.once && hasElapsed(entry.interval, since: entry.lastSent, now: now)
                ? .backOff(observed: entry.lastSent, cap: Self.maxInterval) : nil
        }
    }

    /// Republishes every live resendable entry for `node` now and starts its waits over, for when the node
    /// is known to be reachable again.
    public func kick(node: String, now: Int64) async throws {
        let entries = try await store.entries(scope: scope).filter { $0.node == node }
        try await publishInLaneOrder(entries, now: now) { entry in
            !entry.once && isLive(entry, now: now) ? .restart(Self.firstInterval) : nil
        }
    }

    /// `kick`s every node that has an entry in the scope, for when the link came back after a failure.
    public func kickAll(now: Int64) async throws {
        let nodes = Set(try await store.entries(scope: scope).map(\.node))
        for node in nodes.sorted() {
            try await kick(node: node, now: now)
        }
    }

    /// Publishes every resendable entry that no hub has confirmed yet, for the start of a client: the process
    /// before it may have ended between filing a message and publishing it, or without a link.
    public func kickUnpublished(now: Int64) async throws {
        try await publishInLaneOrder(try await store.entries(scope: scope), now: now) { entry in
            entry.attempts == 0 && !entry.once && isLive(entry, now: now) ? .restart(Self.firstInterval) : nil
        }
    }

    /// Whether an entry may still go out: not expired, and its node is in the roster.
    func isLive(_ entry: OutboxEntry, now: Int64) -> Bool {
        now - TMReceiverRules.skewMs <= entry.deadline && roster.node(entry.node) != nil
    }

    /// Why an entry is given up now, as its counter; nil while it may still go out or wait.
    func dropReason(_ entry: OutboxEntry, now: Int64) -> String? {
        if now - TMReceiverRules.skewMs > entry.deadline {  // expiry first: a revoked, expired entry counts expired
            return "expired"
        }
        return roster.node(entry.node) == nil && isRevoked(entry) ? "dropped.revoked" : nil
    }

    /// Whether the identity key the entry's node had is revoked. False when an older version filed the entry
    /// without it; such an entry waits until it expires.
    private func isRevoked(_ entry: OutboxEntry) -> Bool {
        guard let bytes = entry.nodeKeyID, let key = KeyID(bytes: bytes) else {
            return false
        }
        return roster.isRevoked(key)
    }

    /// Gives an entry up without an ack, which also frees its idempotency key.
    func drop(_ entry: OutboxEntry, counter: String) async throws {
        let removed: OutboxEntry?
        if let keyed = store as? any KeyedOutboxStore {
            removed = try await keyed.removeDropped(scope: scope, envelopeID: entry.envelopeID)
        } else {
            removed = try await store.remove(scope: scope, envelopeID: entry.envelopeID)
        }
        if removed != nil {
            count(counter)
        }
    }
}

/// The end-to-end acks the receiver passes on settle the outbox's entries.
extension Outbox: AckSink {
    /// Removes the entries `envelopeIDs` that were sent to `node`. An ack from another node counts as
    /// `ack.wrong_node` and writes nothing; an unknown id is ignored. A store error counts as `store.failed`
    /// (the entry stays and is resent; the duplicate is acked again).
    public func acked(_ envelopeIDs: [Data], by node: String, scope: String) async {
        guard scope == self.scope else {
            return
        }
        for id in envelopeIDs {
            do {
                guard let entry = try await store.entry(scope: scope, envelopeID: id) else {
                    continue
                }
                if entry.node != node {
                    count("ack.wrong_node")
                } else if try await store.remove(scope: scope, envelopeID: id) != nil {
                    count("acked")
                }
            } catch {
                count("store.failed")
            }
        }
    }
}
