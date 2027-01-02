import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

/// Collects the envelopes a receiver wants to ack and sends them to each sender node in batches, as one
/// sealed `ack` message per batch.
///
/// Feed it the `AckTarget` of each `ReceiveOutcome` with `add`. A node's batch goes out when it holds 256 ids
/// or the oldest id has waited 2 seconds (call `flushDue` about once a second), and everything goes with
/// `flushAll` (before the app suspends). Acks are unordered, unfiled and not resent: a failed publish only
/// counts as `failed`, the sender resends its message, and the duplicate is acked again.
public actor AckBatcher {
    /// The most ids in one batch.
    public static let maxBatch = 256
    /// The longest an id waits for its batch to go out, ms.
    public static let maxDelay: Int64 = 2000

    private struct Pending {
        var ids: [Data] = []
        var seen: Set<Data> = []
        let since: Int64
    }

    private let sealer: EnvelopeSealer
    private let transport: any MailboxTransport
    private var roster: Roster
    private var pending: [String: Pending] = [:]
    private var counters: [String: Int] = [:]

    /// Creates a batcher for the scope of `roster`.
    public init(sealer: EnvelopeSealer, roster: Roster, transport: any MailboxTransport) {
        self.sealer = sealer
        self.roster = roster
        self.transport = transport
    }

    /// Swaps in a newer verified roster of the same scope.
    public func setRoster(_ newRoster: Roster) {
        if newRoster.scope == roster.scope {
            roster = newRoster
        }
    }

    /// How often things happened: `sent` (batches) and `failed` (batches that could not be sealed or published).
    public var counts: [String: Int] {
        counters
    }

    /// Queues the ack of one envelope; a repeated id of the same node is kept once.
    public func add(_ target: AckTarget, now: Int64) async {
        var batch = pending[target.node] ?? Pending(since: now)
        guard batch.seen.insert(target.envelopeID).inserted else {
            return
        }
        batch.ids.append(target.envelopeID)
        pending[target.node] = batch
        if batch.ids.count >= Self.maxBatch {
            await flush(node: target.node, now: now)
        }
    }

    /// Sends the batches whose first id has waited `maxDelay`.
    public func flushDue(now: Int64) async {
        for node in Array(pending.keys) {
            // A flush awaits, so another batch may have been restarted for a later node meanwhile.
            if let since = pending[node]?.since, hasElapsed(Self.maxDelay, since: since, now: now) {
                await flush(node: node, now: now)
            }
        }
    }

    /// Sends every batch now.
    public func flushAll(now: Int64) async {
        for node in Array(pending.keys) {
            await flush(node: node, now: now)
        }
    }

    private func flush(node: String, now: Int64) async {
        guard let batch = pending.removeValue(forKey: node) else {
            return
        }
        do {
            let sealed = try sealer.seal(ackBody(batch.ids), to: node, seq: 0, now: now, roster: roster)
            _ = try await transport.publish(subject: sealed.subject, payload: sealed.payload, msgID: sealed.messageID)
            counters["sent", default: 0] += 1
        } catch {
            counters["failed", default: 0] += 1
        }
    }

    private func ackBody(_ ids: [Data]) throws -> TMBody {
        try TMBody.with {
            $0.kind = TMKinds.ack
            $0.lane = "ack"
            $0.unordered = true
            $0.messageClass = .ack
            $0.from = TMSender.with { $0.kind = .node }
            $0.payload = try TMDeliveryAck.with { $0.envelopeIds = ids }.serializedData()
        }
    }
}
