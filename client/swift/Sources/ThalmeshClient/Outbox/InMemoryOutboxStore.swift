import Foundation

/// An `OutboxStore` that keeps everything in memory. It forgets on exit, so it fits tests and tools, not a
/// device that must survive a kill.
public actor InMemoryOutboxStore: OutboxStore {
    private struct Key: Hashable {
        let scope: String
        let envelopeID: Data
    }

    private var stored: [Key: OutboxEntry] = [:]
    private var seqs: [String: UInt64] = [:]
    fileprivate var keys: [[String]: (envelopeID: Data, filed: Int64)] = [:]

    /// Creates an empty store.
    public init() {}

    public func put(_ entry: OutboxEntry) {
        stored[Key(scope: entry.scope, envelopeID: entry.envelopeID)] = entry
    }

    public func entry(scope: String, envelopeID: Data) -> OutboxEntry? {
        stored[Key(scope: scope, envelopeID: envelopeID)]
    }

    public func markSent(
        scope: String, envelopeID: Data, lastSent: Int64, schedule: OutboxSchedule, attemptsDelta: Int
    ) -> Bool {
        let key = Key(scope: scope, envelopeID: envelopeID)
        guard let current = stored[key] else {
            return false
        }
        stored[key] = current.marked(lastSent: lastSent, schedule: schedule, attemptsDelta: attemptsDelta)
        return true
    }

    public func remove(scope: String, envelopeID: Data) -> OutboxEntry? {
        stored.removeValue(forKey: Key(scope: scope, envelopeID: envelopeID))
    }

    public func entries(scope: String) -> [OutboxEntry] {
        stored.values.filter { $0.scope == scope }.sorted {
            $0.lastSent != $1.lastSent
                ? $0.lastSent < $1.lastSent
                : $0.envelopeID.lexicographicallyPrecedes($1.envelopeID)
        }
    }

    public func nextSeq(scope: String, lane: String) -> UInt64 {
        let key = scope + "\u{0}" + lane
        let next = (seqs[key] ?? 0) + 1
        seqs[key] = next
        return next
    }
}

extension InMemoryOutboxStore: KeyedOutboxStore {
    func envelopeID(scope: String, key: String, since: Int64) -> Data? {
        keys[[scope, key]].flatMap { $0.filed > since ? $0.envelopeID : nil }
    }

    func put(_ entry: OutboxEntry, key: String, filed: Int64, forgettingBefore since: Int64) {
        keys = keys.filter { $0.value.filed > since }
        keys[[entry.scope, key]] = (entry.envelopeID, filed)
        put(entry)
    }

    func removeDropped(scope: String, envelopeID: Data) -> OutboxEntry? {
        guard let entry = remove(scope: scope, envelopeID: envelopeID) else {
            return nil
        }
        keys = keys.filter { $0.key.first != scope || $0.value.envelopeID != envelopeID }
        return entry
    }
}
