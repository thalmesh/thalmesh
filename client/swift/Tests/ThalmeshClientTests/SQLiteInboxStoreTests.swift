import XCTest
import ThalmeshMessaging

@testable import ThalmeshClient

/// What is specific to the SQLite store: settings, durability across reopening, paging and migration.
final class SQLiteInboxStoreTests: XCTestCase {
    private let lane = LaneKey(scope: "scope-a", node: "node-a", lane: "chat")

    func testOpensInWalWithFullSyncAtSchemaVersionOne() async throws {
        let store = try SQLiteInboxStore(url: makeTempDirectory().appendingPathComponent("inbox.sqlite"))
        let settings = try await [
            store.pragma("journal_mode"), store.pragma("synchronous"), store.pragma("fullfsync"),
            store.pragma("user_version"), store.pragma("busy_timeout"),
        ]
        XCTAssertEqual(settings, ["wal", "2", "1", "1", "5000"])
    }

    func testEverythingSurvivesReopening() async throws {
        let url = try makeTempDirectory().appendingPathComponent("inbox.sqlite")
        let first = try SQLiteInboxStore(url: url)
        try await fill(first)
        await first.close()
        let store = try SQLiteInboxStore(url: url)
        let open = try await store.unsettled(scope: "scope-a", after: nil, limit: 10)
        let waiting = try await store.entry("waiting")
        let refiled = try await store.file(sqliteTestEntry("settled", seq: 1))
        let floor = try await store.laneFloor(lane)
        let skipped = try await store.skipped(lane)
        XCTAssertEqual(open.map(\.key), ["waiting"])
        XCTAssertEqual(waiting, sqliteTestEntry("waiting", seq: 2, filedAt: 5))
        XCTAssertFalse(refiled, "the settled marker survived")
        XCTAssertEqual(floor, 1)
        XCTAssertEqual(skipped, [TMSeqRange(from: 7, to: 8)])
    }

    func testPagingAcrossManyEntriesVisitsEachOnceInOrder() async throws {
        let store = try SQLiteInboxStore(url: makeTempDirectory().appendingPathComponent("inbox.sqlite"))
        for index in 0..<250 {
            let node = "node-\(index % 3)"
            _ = try await store.file(sqliteTestEntry(String(format: "k%03d", index), seq: UInt64(index / 3), node: node))
        }
        var seen: [InboxEntry] = []
        var cursor: InboxCursor?
        while case let page = try await store.unsettled(scope: "scope-a", after: cursor, limit: 64), !page.isEmpty {
            XCTAssertLessThanOrEqual(page.count, 64)
            seen += page
            cursor = page.last?.cursor
        }
        XCTAssertEqual(seen.count, 250)
        XCTAssertEqual(seen.map(\.cursor), seen.map(\.cursor).sorted())
        XCTAssertEqual(Set(seen.map(\.key)).count, 250)
    }

    func testTextWithAnEmbeddedNulAndAnEmptyBodyRoundTrip() async throws {
        let store = try SQLiteInboxStore(url: makeTempDirectory().appendingPathComponent("inbox.sqlite"))
        let odd = InboxEntry(
            key: "a\0b", lane: LaneKey(scope: "scope-a", node: "n\0", lane: "chat"), seq: 1, filedAt: 1, body: Data(),
            signer: Data(count: 16))
        _ = try await store.file(odd)
        let read = try await store.entry("a\0b")
        XCTAssertEqual(read, odd)
    }

    func testAFreshFileIsMigratedStepByStepAndAFailedStepChangesNothing() throws {
        let path = try makeTempDirectory().appendingPathComponent("raw.sqlite").path
        let db = try SQLiteDatabase(path: path)
        let steps = ["CREATE TABLE a(x)", "CREATE TABLE b(x)"]
        try SQLiteSchema.migrate(db, steps: Array(steps.prefix(1)))
        XCTAssertEqual(try db.text("PRAGMA user_version"), "1")
        XCTAssertThrowsError(try SQLiteSchema.migrate(db, steps: steps + ["CREATE TABLE a(x)"]))
        XCTAssertEqual(try db.text("PRAGMA user_version"), "2", "the step that worked stays, the failing one rolled back")
        XCTAssertNoThrow(try SQLiteSchema.migrate(db, steps: steps))
        XCTAssertThrowsError(try SQLiteSchema.migrate(db, steps: ["CREATE TABLE a(x)"]), "newer than the steps")
    }

    func testANegativeSchemaVersionIsRefusedNotTrapped() throws {
        let db = try SQLiteDatabase(path: makeTempDirectory().appendingPathComponent("raw.sqlite").path)
        try db.execute("PRAGMA user_version = -5")
        XCTAssertThrowsError(try SQLiteSchema.migrate(db, steps: ["CREATE TABLE a(x)"])) {
            XCTAssertEqual(($0 as? SQLiteError)?.code, -4)
        }
        XCTAssertEqual(try db.text("PRAGMA user_version"), "-5", "left alone")
    }

    func testAClosedStoreThrowsAndClosingTwiceIsFine() async throws {
        let store = try SQLiteInboxStore(url: makeTempDirectory().appendingPathComponent("inbox.sqlite"))
        _ = try await store.file(sqliteTestEntry("a", seq: 1))
        await store.close()
        await store.close()
        do {
            _ = try await store.file(sqliteTestEntry("b", seq: 2))
            XCTFail("a closed store must not file")
        } catch {
            XCTAssertEqual((error as? SQLiteError)?.code, -3)
        }
        let read = try? await store.unsettled(scope: "scope-a", after: nil, limit: 1)
        XCTAssertNil(read)
    }

    private func fill(_ store: SQLiteInboxStore) async throws {
        _ = try await store.file(sqliteTestEntry("settled", seq: 1))
        _ = try await store.file(sqliteTestEntry("waiting", seq: 2, filedAt: 5))
        try await store.settle("settled", at: 9)
        try await store.setLaneFloor(lane, floor: 1, skipped: [TMSeqRange(from: 7, to: 8)], at: 9)
    }
}
