import Foundation
import ThalmeshMessaging

@testable import ThalmeshClient

struct StoreFailure: Error {}

/// An in-memory store with switches for the tests: a gate that holds `file` calls until opened (to force a
/// suspension at that point), and failures on demand.
actor TestInboxStore: InboxStore {
    let inner = InMemoryInboxStore()
    private(set) var fileCalls = 0
    private var gateArmed = false
    private var arrived = 0
    private var gateWaiters: [CheckedContinuation<Void, Never>] = []
    private var arrivalWaiters: [(count: Int, continuation: CheckedContinuation<Void, Never>)] = []

    var failFile = false
    var failEntries = false
    var failFloorReads = false
    var failFloorWrites = false
    var unsettledFailures = 0
    private(set) var unsettledCalls = 0
    private(set) var pruneCutoffs: [Int64] = []
    private(set) var settleTimes: [String: Int64] = [:]

    func set(
        failFile: Bool? = nil, failEntries: Bool? = nil, failFloorReads: Bool? = nil, failFloorWrites: Bool? = nil,
        unsettledFailures: Int? = nil
    ) {
        self.failFile = failFile ?? self.failFile
        self.failEntries = failEntries ?? self.failEntries
        self.failFloorReads = failFloorReads ?? self.failFloorReads
        self.failFloorWrites = failFloorWrites ?? self.failFloorWrites
        self.unsettledFailures = unsettledFailures ?? self.unsettledFailures
    }

    /// The next `file` call stops before it files, until `openGate`.
    func armGate() {
        gateArmed = true
    }

    /// Returns once `count` `file` calls are waiting at the gate.
    func waitForArrivals(_ count: Int) async {
        if arrived >= count {
            return
        }
        await withCheckedContinuation { arrivalWaiters.append((count, $0)) }
    }

    func openGate() {
        let waiting = gateWaiters
        gateWaiters = []
        waiting.forEach { $0.resume() }
    }

    func file(_ entry: InboxEntry) async throws -> Bool {
        fileCalls += 1
        if gateArmed {
            gateArmed = false
            arrived += 1
            let ready = arrivalWaiters.filter { $0.count <= arrived }
            arrivalWaiters.removeAll { $0.count <= arrived }
            ready.forEach { $0.continuation.resume() }
            await withCheckedContinuation { gateWaiters.append($0) }
        }
        if failFile {
            throw StoreFailure()
        }
        return await inner.file(entry)
    }

    func unfile(_ key: String) async throws {
        await inner.unfile(key)
    }

    func settle(_ key: String, at: Int64) async throws {
        settleTimes[key] = at
        await inner.settle(key, at: at)
    }

    func entry(_ key: String) async throws -> InboxEntry? {
        if failEntries {
            throw StoreFailure()
        }
        return await inner.entry(key)
    }

    func unsettled(scope: String, after cursor: InboxCursor?, limit: Int) async throws -> [InboxEntry] {
        unsettledCalls += 1
        if unsettledFailures > 0 {
            unsettledFailures -= 1
            throw StoreFailure()
        }
        return await inner.unsettled(scope: scope, after: cursor, limit: limit)
    }

    func laneFloor(_ lane: LaneKey) async throws -> UInt64 {
        if failFloorReads {
            throw StoreFailure()
        }
        return await inner.laneFloor(lane)
    }

    func setLaneFloor(_ lane: LaneKey, floor: UInt64, skipped: [TMSeqRange], at: Int64) async throws {
        if failFloorWrites {
            throw StoreFailure()
        }
        await inner.setLaneFloor(lane, floor: floor, skipped: skipped, at: at)
    }

    func prune(before cutoff: Int64) async throws {
        pruneCutoffs.append(cutoff)
        await inner.prune(before: cutoff)
    }
}
