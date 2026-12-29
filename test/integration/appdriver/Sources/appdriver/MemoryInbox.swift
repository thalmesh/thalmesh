import Foundation
import ThalmeshClient
import ThalmeshMessaging

/// The app's INBOX kept in memory for the length of one driver run. The app client ships only the protocol and a
/// durable store the driver cannot use (it needs a database file and app storage), and a run is short.
actor MemoryInbox: InboxStore {
    private var entries: [String: InboxEntry] = [:]
    private var settled: Set<String> = []
    private var floors: [LaneKey: UInt64] = [:]

    func isFiled(key: String) async -> Bool { entries[key] != nil }

    func file(_ entry: InboxEntry) async throws -> Bool {
        if entries[entry.key] != nil {
            return false
        }
        entries[entry.key] = entry
        return true
    }

    func unfile(key: String) async {
        entries[key] = nil
        settled.remove(key)
    }

    func settle(key: String) async { settled.insert(key) }

    func unsettled(scope: String, after cursor: InboxCursor?, limit: Int) async -> [InboxEntry] {
        let open = entries.values.filter { entry in
            entry.scope == scope && !settled.contains(entry.key) && (cursor?.precedes(entry) ?? true)
        }
        let sorted = open.sorted { ($0.node, $0.lane, $0.seq, $0.key) < ($1.node, $1.lane, $1.seq, $1.key) }
        return Array(sorted.prefix(limit))
    }

    func entry(key: String) async -> InboxEntry? {
        settled.contains(key) ? nil : entries[key]
    }

    func laneFloor(_ lane: LaneKey) async -> UInt64 { floors[lane] ?? 0 }

    func setLaneFloor(_ lane: LaneKey, floor: UInt64, skipped: [TMSeqRange]) async { floors[lane] = floor }

    func prune(before cutoff: Int64) async {}
}
