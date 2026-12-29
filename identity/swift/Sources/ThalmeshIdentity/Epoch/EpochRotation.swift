import Foundation
import ThalmeshMessaging

/// Rotation, retention and records of epoch keys (contracts 1.3, SPEC 3).
public enum EpochRotation {
    /// How long a key is kept after its successor was published: 8 days.
    public static let retentionMs: Int64 = 8 * 24 * 3_600_000
    /// Rotation interval of nodes: 24 h.
    public static let nodeIntervalMs: Int64 = 24 * 3_600_000
    /// Rotation interval of the app: 6 h.
    public static let appIntervalMs: Int64 = 6 * 3_600_000

    /// The ids of keys to delete at `now`, sorted by id: a key goes once its
    /// successor was published `retentionMs` ago (superseded_at + 8 d,
    /// contracts 1.3). A key whose successor was never published is never
    /// deletable, nor is the newest key, so a device that was off for days
    /// still opens what was sealed to its last key.
    public static func deletable(_ keys: [EpochKey], now: Int64) -> [KeyID] {
        deletable(keys.map { ($0.id, $0.createdAtUnixMs, $0.supersededAtUnixMs) }, now: now)
    }

    /// The rule of `deletable` over (id, created_at, superseded_at) alone.
    /// The newest is the latest created_at, the greater id on a tie. The sum
    /// superseded_at + 8 d saturates: one that would overflow is never due.
    static func deletable(_ keys: [(id: KeyID, createdAtUnixMs: Int64, supersededAtUnixMs: Int64)], now: Int64) -> [KeyID] {
        guard let current = keys.max(by: { a, b in
            a.createdAtUnixMs < b.createdAtUnixMs || a.createdAtUnixMs == b.createdAtUnixMs && a.id < b.id
        }) else {
            return []
        }
        return keys
            .filter { key in
                guard key.id != current.id, key.supersededAtUnixMs != 0 else {
                    return false
                }
                let (due, overflow) = key.supersededAtUnixMs.addingReportingOverflow(retentionMs)
                return !overflow && now >= due
            }
            .map(\.id)
            .sorted()
    }

    /// Whether a rotation is due: no key yet, or the newest at least
    /// `intervalMs` old.
    public static func due(_ keys: [EpochKey], now: Int64, intervalMs: Int64) -> Bool {
        guard let newest = newest(keys) else {
            return true
        }
        return age(createdAtUnixMs: newest.createdAtUnixMs, now: now) >= intervalMs
    }

    /// How old a key is at `now`, in ms (saturating). Senders log a warning
    /// above 7 days and still send; the app warns about its own key above
    /// 3 days.
    public static func age(createdAtUnixMs: Int64, now: Int64) -> Int64 {
        let (diff, overflow) = now.subtractingReportingOverflow(createdAtUnixMs)
        return overflow ? (createdAtUnixMs < 0 ? Int64.max : Int64.min) : diff
    }

    /// The key with the latest created_at; on a tie the greater id, so every
    /// call picks the same one.
    static func newest(_ keys: [EpochKey]) -> EpochKey? {
        keys.max { a, b in
            a.createdAtUnixMs < b.createdAtUnixMs || a.createdAtUnixMs == b.createdAtUnixMs && a.id < b.id
        }
    }

    /// Runs one rotation step in the order of contracts 1.3: generate when
    /// due, write the private part to the store, publish the newest key's
    /// record (on every call, also when no rotation is due: the put is
    /// idempotent, and a key whose first publish failed goes out on the next
    /// call), and only after a successful publish mark every older key not yet
    /// marked as superseded at `now`; deletion counts from there. The app's
    /// interval is `appIntervalMs`.
    public static func rotate(
        store: any EpochKeyStore,
        signer: any IdentitySigner,
        scope: String,
        nodeID: String,
        publisher: any EpochKeyPublisher,
        now: Int64,
        intervalMs: Int64
    ) throws -> RotationResult {
        let (keys, unreadable, current) = try prepare(store: store, now: now, intervalMs: intervalMs)
        try publisher.publish(record(signer: signer, scope: scope, nodeID: nodeID, key: current))
        return try finish(store: store, keys: keys, unreadable: unreadable, current: current, now: now)
    }

    /// Lists the keys and generates and saves a new one when a rotation is due. Returns the keys, the unreadable
    /// entries and the newest key, which is the one to publish.
    static func prepare(
        store: any EpochKeyStore,
        now: Int64,
        intervalMs: Int64
    ) throws -> (keys: [EpochKey], unreadable: [any Error], current: EpochKey) {
        var (keys, unreadable) = try store.list()
        if due(keys, now: now, intervalMs: intervalMs) {
            let fresh = EpochKey.generate(nowUnixMs: now)
            try store.save(fresh)
            keys.append(fresh)
        }
        guard let current = newest(keys) else {
            throw IdentityError.noEpochKey
        }
        return (keys, unreadable, current)
    }

    /// After a successful publish of `current`: marks older keys as superseded at `now` and deletes those due.
    static func finish(
        store: any EpochKeyStore,
        keys: [EpochKey],
        unreadable: [any Error],
        current: EpochKey,
        now: Int64
    ) throws -> RotationResult {
        var keys = keys
        for i in keys.indices where keys[i].id != current.id && keys[i].supersededAtUnixMs == 0 {
            try store.markSuperseded(keys[i].id, atUnixMs: now)
            keys[i] = keys[i].superseded(at: now)
        }
        var deleted: [KeyID] = []
        for id in deletable(keys, now: now) {
            try store.delete(id)
            deleted.append(id)
        }
        return RotationResult(current: current, deleted: deleted, unreadable: unreadable)
    }

    /// Builds the signed EpochKeyRecord that publishes `key`.
    public static func record(
        signer: any IdentitySigner,
        scope: String,
        nodeID: String,
        key: EpochKey
    ) throws -> TMSignedRecord {
        var rec = TMEpochKeyRecord()
        rec.scope = scope
        rec.nodeID = nodeID
        rec.epochKeyID = key.id.bytes
        rec.publicKey = key.publicKey
        rec.createdAtUnixMs = key.createdAtUnixMs
        return try RosterRecord.sign(signer: signer, type: .epochKey, message: rec)
    }
}
