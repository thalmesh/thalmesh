import Foundation
import ThalmeshMessaging

/// An `InboxStore` that keeps everything in memory. It forgets on exit, so it fits tests and tools, not a
/// device that must survive a kill.
public actor InMemoryInboxStore: InboxStore {
    private struct Stored {
        var entry: InboxEntry
        var settledAt: Int64?
    }

    private struct Floor {
        var value: UInt64
        var at: Int64
    }

    private struct Skip {
        var range: TMSeqRange
        var at: Int64
    }

    private var stored: [String: Stored] = [:]
    private var floors: [LaneKey: Floor] = [:]
    private var skips: [LaneKey: [Skip]] = [:]

    /// Creates an empty store.
    public init() {}

    public func file(_ entry: InboxEntry) -> Bool {
        guard stored[entry.key] == nil else {
            return false
        }
        stored[entry.key] = Stored(entry: entry)
        return true
    }

    public func unfile(_ key: String) {
        stored[key] = nil
    }

    public func settle(_ key: String, at: Int64) {
        if stored[key]?.settledAt == nil {
            stored[key]?.settledAt = at
        }
    }

    public func entry(_ key: String) -> InboxEntry? {
        guard let s = stored[key], s.settledAt == nil else {
            return nil
        }
        return s.entry
    }

    public func unsettled(scope: String, after cursor: InboxCursor?, limit: Int) -> [InboxEntry] {
        guard limit > 0 else {
            return []
        }
        var open = stored.values.filter { $0.settledAt == nil && $0.entry.lane.scope == scope }.map(\.entry)
        if let cursor {
            open = open.filter { $0.cursor > cursor }
        }
        return Array(open.sorted { $0.cursor < $1.cursor }.prefix(limit))
    }

    public func laneFloor(_ lane: LaneKey) -> UInt64 {
        floors[lane]?.value ?? 0
    }

    public func setLaneFloor(_ lane: LaneKey, floor: UInt64, skipped: [TMSeqRange], at: Int64) {
        let old = floors[lane]
        floors[lane] = Floor(value: max(floor, old?.value ?? 0), at: max(at, old?.at ?? at))
        let added = skipped.filter { $0.from <= $0.to }.map { Skip(range: $0, at: at) }
        skips[lane] = Self.merged((skips[lane] ?? []) + added)
    }

    public func prune(before cutoff: Int64) {
        stored = stored.filter { $0.value.settledAt.map { $0 >= cutoff } ?? true }
        let live = Set(stored.values.filter { $0.settledAt == nil }.map(\.entry.lane))
        floors = floors.filter { $0.value.at >= cutoff || live.contains($0.key) }
        var kept: [LaneKey: [Skip]] = [:]
        for (lane, list) in skips {
            let rest = live.contains(lane) ? list : list.filter { $0.at >= cutoff }
            if !rest.isEmpty {
                kept[lane] = rest
            }
        }
        skips = kept
    }

    /// Whether `key` is known, settled or not (for tests and tools).
    public func contains(_ key: String) -> Bool {
        stored[key] != nil
    }

    /// The ranges recorded as skipped on `lane`, merged and in seq order (for tests and tools).
    public func skipped(_ lane: LaneKey) -> [TMSeqRange] {
        (skips[lane] ?? []).map(\.range)
    }

    /// Sorts by seq and joins ranges that overlap or touch; a joined range takes the later stamp.
    private static func merged(_ list: [Skip]) -> [Skip] {
        var out: [Skip] = []
        for skip in list.sorted(by: { $0.range.from < $1.range.from }) {
            if let last = out.last, last.range.to == UInt64.max || skip.range.from <= last.range.to + 1 {
                out[out.count - 1].range.to = max(last.range.to, skip.range.to)
                out[out.count - 1].at = max(last.at, skip.at)
            } else {
                out.append(skip)
            }
        }
        return out
    }
}
