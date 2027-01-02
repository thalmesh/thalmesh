import Foundation
import ThalmeshIdentity
import ThalmeshMessaging

/// The sending half of a device: seals messages, publishes them, and resends each until the destination
/// acks it or it expires.
///
/// `send` assigns the lane's seq, seals with `EnvelopeSealer`, files the sealed bytes in the `OutboxStore` and
/// publishes once. The caller then calls `resendDue` now and then (about once a minute is enough) and `kick`
/// when a node comes back. Resends send the same bytes with the same hub dedup id, so a hub that already has
/// the message stores nothing. Every method takes the clock as `now` (unix ms) and every publish needs a link:
/// call `connect()` on the transport first. A failed publish is not an error here; the entry stays filed.
///
/// An entry stays sealed to the destination's epoch key that was current when it was sent. If the destination
/// rotates and drops that key before acking, the resends cannot be opened and the entry expires at its deadline.
public actor Outbox {
    /// The wait before the first resend; it doubles after each.
    public static let firstInterval: Int64 = 10 * 60 * 1000
    /// The longest wait between resends.
    public static let maxInterval: Int64 = 6 * 60 * 60 * 1000
    /// How long a key of `send` is remembered.
    public static let idempotencyLifetime: Int64 = 7 * 24 * 60 * 60 * 1000
    /// How long a once message lives.
    public static let onceLifetime: Int64 = 10 * 60 * 1000

    let scope: String
    let sealer: EnvelopeSealer
    let store: any OutboxStore
    let transport: any MailboxTransport
    var roster: Roster
    /// The sends with an idempotency key that are being filed, by key.
    private var filing: [String: Task<Data, Error>] = [:]
    var counters: [String: Int] = [:]

    /// Creates an outbox for the scope of `roster`, which must already be verified (`Roster.load`).
    public init(
        sealer: EnvelopeSealer,
        roster: Roster,
        store: any OutboxStore,
        transport: any MailboxTransport
    ) {
        self.scope = roster.scope
        self.sealer = sealer
        self.roster = roster
        self.store = store
        self.transport = transport
    }

    /// Swaps in a newer verified roster of the same scope (another scope is ignored). Entries for a node whose key
    /// was revoked are dropped by the next `resendDue`; those for a node that is missing for another reason wait.
    public func setRoster(_ newRoster: Roster) {
        if newRoster.scope == scope {
            roster = newRoster
        }
    }

    /// How often things happened: `published`, `publish.failed`, `acked`, `ack.wrong_node`, `expired`,
    /// `dropped.revoked`, `store.failed`.
    public var counts: [String: Int] {
        counters
    }

    /// Seals `body` for `node`, files it and publishes it once; returns the envelope id.
    ///
    /// The caller sets `kind`, `lane`, `payload` and, as needed, `unordered`, `once`, `expires_at`, `re`,
    /// `from` and `message_class`; `once` caps the expiry at ten minutes. The sealer stamps the rest.
    /// - Throws: `SendError` for a body no receiver would take (nothing is filed and no seq is used), or a
    ///   store error. An ordered message whose seq was already taken when sealing failed (`IdentityError.tooLarge`)
    ///   or the store `put` failed has used that seq up and leaves a gap in its lane; the receiver gives the gap
    ///   up after its gap wait.
    ///
    /// `idempotencyKey` names the message for a caller that may send it again, after a kill for instance. A send
    /// with a key that filed a message in the last 7 days files nothing and returns that message's envelope id,
    /// also when it was acked meanwhile; its body and node are not compared. A message that was given up without
    /// an ack (expired, or its node revoked) no longer holds its key. Nil or empty: no key. Only the
    /// stores of this library remember keys; with another `OutboxStore` the key has no effect after the first
    /// send returned.
    @discardableResult
    public func send(_ body: TMBody, to node: String, now: Int64, idempotencyKey: String? = nil) async throws -> Data {
        let id = try await file(body, to: node, now: now, idempotencyKey: idempotencyKey)
        try await publishFiled(id, now: now)
        return id
    }

    /// The first half of `send`: seals `body` and files it. Needs no link. If the process ends before
    /// `publishFiled`, the next one publishes it with `kickUnpublished`, unless it is a once message.
    func file(_ body: TMBody, to node: String, now: Int64, idempotencyKey: String? = nil) async throws -> Data {
        guard let key = idempotencyKey, !key.isEmpty else {
            return try await fileNew(body, to: node, now: now, key: nil)
        }
        if let running = filing[key] {
            return try await running.value
        }
        let task = Task { try await fileOnce(body, to: node, now: now, key: key) }
        filing[key] = task
        defer { filing[key] = nil }
        return try await task.value
    }

    private func fileOnce(_ body: TMBody, to node: String, now: Int64, key: String) async throws -> Data {
        let since = now - Self.idempotencyLifetime
        if let keyed = store as? any KeyedOutboxStore,
            let earlier = try await keyed.envelopeID(scope: scope, key: key, since: since)
        {
            // The resend pass may not have dropped it yet: a message that is given up is not the one to return.
            guard let entry = try await store.entry(scope: scope, envelopeID: earlier),
                let counter = dropReason(entry, now: now)
            else {
                return earlier
            }
            try await drop(entry, counter: counter)
        }
        return try await fileNew(body, to: node, now: now, key: key)
    }

    private func fileNew(_ body: TMBody, to node: String, now: Int64, key: String?) async throws -> Data {
        try sealer.check(body, to: node, roster: roster)
        var capped = body
        if body.once {
            let latest = now + Self.onceLifetime
            capped.expiresAtUnixMs = body.expiresAtUnixMs == 0 ? latest : min(body.expiresAtUnixMs, latest)
        }
        let seq = body.unordered ? 0 : try await store.nextSeq(scope: scope, lane: body.lane)
        let sealed = try sealer.seal(capped, to: node, seq: seq, now: now, roster: roster)
        var entry = OutboxEntry(
            scope: scope,
            envelopeID: sealed.envelopeID,
            node: node,
            nodeKeyID: roster.node(node)?.keyID.bytes,
            subject: sealed.subject,
            payload: sealed.payload,
            deadline: sealed.deadline,
            once: body.once,
            lastSent: now,
            interval: Self.firstInterval)
        entry.slot = body.unordered ? nil : LaneSlot(lane: body.lane, seq: seq)
        if let key, let keyed = store as? any KeyedOutboxStore {
            try await keyed.put(entry, key: key, filed: now, forgettingBefore: now - Self.idempotencyLifetime)
        } else {
            try await store.put(entry)
        }
        return sealed.envelopeID
    }

    /// The second half of `send`: publishes a filed entry for the first time. Does nothing when a resend
    /// published or dropped it while the caller connected, or when it expired or its node left the roster
    /// meanwhile (`resendDue` then drops it, or sends it once the node is back). Unsent lines ahead of it in its
    /// lane go out first.
    func publishFiled(_ envelopeID: Data, now: Int64) async throws {
        guard let entry = try await store.entry(scope: scope, envelopeID: envelopeID), entry.attempts == 0,
            isLive(entry, now: now)
        else {
            return
        }
        try await publishAfterItsLane(entry, now: now)
    }

    /// Publishes `entry` and records the attempt with one conditional store write, whether it worked or not,
    /// so a failing link is retried on the schedule and not on every pass. An entry acked meanwhile stays gone.
    /// Returns whether the hub took it.
    @discardableResult
    func publish(_ entry: OutboxEntry, schedule: OutboxSchedule, now: Int64) async throws -> Bool {
        var delta = 0
        do {
            _ = try await transport.publish(subject: entry.subject, payload: entry.payload, msgID: entry.messageID)
            count("published")
            delta = 1
        } catch {
            count("publish.failed")
        }
        _ = try await store.markSent(
            scope: scope, envelopeID: entry.envelopeID, lastSent: now, schedule: schedule, attemptsDelta: delta)
        return delta == 1
    }

    func count(_ name: String) {
        counters[name, default: 0] += 1
    }
}
