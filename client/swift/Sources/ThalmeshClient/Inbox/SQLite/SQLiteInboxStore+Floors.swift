import Foundation
import ThalmeshMessaging

extension SQLiteInboxStore {
    public func laneFloor(_ lane: LaneKey) throws -> UInt64 {
        try db.query("SELECT floor_seq FROM floors WHERE scope = ? AND node = ? AND lane = ?", Self.args(lane)) {
            $0.seq(0)
        }.first ?? 0
    }

    public func setLaneFloor(_ lane: LaneKey, floor: UInt64, skipped: [TMSeqRange], at: Int64) throws {
        let key = Self.args(lane)
        try db.transaction {
            try db.run(
                """
                INSERT INTO floors(scope, node, lane, floor_seq, stamp) VALUES(?, ?, ?, ?, ?)
                ON CONFLICT(scope, node, lane) DO UPDATE SET
                    floor_seq = MAX(floor_seq, excluded.floor_seq), stamp = MAX(stamp, excluded.stamp)
                """,
                key + [.seq(floor), .int(at)])
            let added = skipped.filter { $0.from <= $0.to }.map { StampedSeqRange(range: $0, stamp: at) }
            guard !added.isEmpty else {
                return
            }
            let merged = StampedSeqRange.merged(try ranges(of: lane) + added)
            try db.run("DELETE FROM skipped WHERE scope = ? AND node = ? AND lane = ?", key)
            for item in merged {
                try db.run(
                    "INSERT INTO skipped(scope, node, lane, from_seq, to_seq, stamp) VALUES(?, ?, ?, ?, ?, ?)",
                    key + [.seq(item.range.from), .seq(item.range.to), .int(item.stamp)])
            }
        }
    }

    public func prune(before cutoff: Int64) throws {
        try db.transaction {
            try db.run("DELETE FROM seen WHERE settled_at IS NOT NULL AND settled_at < ?", [.int(cutoff)])
            for table in ["floors", "skipped"] {
                try db.run(
                    """
                    DELETE FROM \(table) WHERE stamp < ? AND NOT EXISTS (
                        SELECT 1 FROM seen WHERE seen.scope = \(table).scope AND seen.node = \(table).node
                            AND seen.lane = \(table).lane AND seen.settled_at IS NULL)
                    """,
                    [.int(cutoff)])
            }
        }
    }

    /// The ranges recorded as skipped on `lane`, merged and in seq order (for tests and tools).
    public func skipped(_ lane: LaneKey) throws -> [TMSeqRange] {
        try ranges(of: lane).map(\.range)
    }

    private func ranges(of lane: LaneKey) throws -> [StampedSeqRange] {
        try db.query(
            "SELECT from_seq, to_seq, stamp FROM skipped WHERE scope = ? AND node = ? AND lane = ? ORDER BY from_seq",
            Self.args(lane)
        ) { StampedSeqRange(range: TMSeqRange(from: $0.seq(0), to: $0.seq(1)), stamp: $0.int(2)) }
    }

    private static func args(_ lane: LaneKey) -> [SQLiteValue] {
        [.text(lane.scope), .text(lane.node), .text(lane.lane)]
    }
}
