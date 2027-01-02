import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// What only a file-backed outbox store can do: keep its state across a reopen, and recover from damage.
final class SQLiteOutboxStoreTests: XCTestCase {
    private func file() throws -> URL {
        try makeTempDirectory().appendingPathComponent("outbox.sqlite")
    }

    func testReopenKeepsEntriesAndTheirSchedule() async throws {
        let url = try file()
        let first = try SQLiteOutboxStore(url: url)
        try await first.put(outboxTestEntry(1, lastSent: 100, interval: 600))
        try await first.put(outboxTestEntry(2, lastSent: 50, once: true))
        _ = try await first.markSent(
            scope: "scope-a", envelopeID: outboxTestID(1), lastSent: 400, schedule: .restart(1200), attemptsDelta: 2)
        await first.close()
        let second = try SQLiteOutboxStore(url: url)
        let all = try await second.entries(scope: "scope-a")
        XCTAssertEqual(all.map(\.envelopeID), [outboxTestID(2), outboxTestID(1)])
        XCTAssertEqual([all[1].lastSent, all[1].interval], [400, 1200])
        XCTAssertEqual(all[1].attempts, 2)
        XCTAssertEqual(all[1].payload, outboxTestEntry(1).payload)
        XCTAssertTrue(all[0].once)
    }

    func testNextSeqNeverRepeatsAcrossAReopen() async throws {
        let url = try file()
        let first = try SQLiteOutboxStore(url: url)
        var seen: [UInt64] = []
        for _ in 0..<3 {
            seen.append(try await first.nextSeq(scope: "scope-a", lane: "chat"))
        }
        await first.close()
        let second = try SQLiteOutboxStore(url: url)
        seen.append(try await second.nextSeq(scope: "scope-a", lane: "chat"))
        let otherLane = try await second.nextSeq(scope: "scope-a", lane: "files")
        XCTAssertEqual(seen, [1, 2, 3, 4])
        XCTAssertEqual(otherLane, 1)
    }

    func testTheStoreUsesTheDurableSettings() async throws {
        let store = try SQLiteOutboxStore(url: try file())
        let journal = try await store.db.text("PRAGMA journal_mode")
        let synchronous = try await store.db.text("PRAGMA synchronous")
        let version = try await store.db.text("PRAGMA user_version")
        XCTAssertEqual([journal, synchronous, version], ["wal", "2", "3"])
    }

    func testAFileOfTheFirstVersionKeepsItsEntriesWhichHaveNoNodeKey() async throws {
        let url = try file()
        let old = try SQLiteDatabase(path: url.path)
        try SQLiteSchema.configure(old, steps: Array(SQLiteOutboxStore.steps.prefix(1)))
        try old.execute(
            """
            INSERT INTO outbox VALUES('scope-a', x'01', 'node-b', 'mail.node-b', x'02', 9, 0, 5, 1, 600)
            """)
        old.close()
        let store = try SQLiteOutboxStore(url: url)
        let all = try await store.entries(scope: "scope-a")
        XCTAssertEqual(all, [
            OutboxEntry(
                scope: "scope-a", envelopeID: Data([1]), node: "node-b", nodeKeyID: nil, subject: "mail.node-b",
                payload: Data([2]), deadline: 9, once: false, lastSent: 5, attempts: 1, interval: 600)
        ])
    }

    func testADamagedFileIsMovedAsideAndAFreshStoreStarts() async throws {
        let url = try file()
        try Data("this is not a database, but long enough to be read as a header".utf8).write(to: url)
        let store = try SQLiteOutboxStore.openRecovering(url: url, clock: { Date(timeIntervalSince1970: 5) })
        let moved = try XCTUnwrap(store.recoveredFrom)
        XCTAssertEqual(moved.lastPathComponent, "outbox.sqlite.corrupt-5000")
        XCTAssertTrue(FileManager.default.fileExists(atPath: moved.path))
    }

    /// The receiver keeps each lane's floor and drops a seq at or below it, so a store that starts over must not.
    func testAfterARecoveryTheSeqsGoOnAboveWhatTheLostFileHadUsed() async throws {
        let url = try file()
        let first = try SQLiteOutboxStore(url: url)
        var used: UInt64 = 0
        for _ in 0..<3 {
            used = try await first.nextSeq(scope: "scope-a", lane: "chat")
        }
        await first.close()
        try Data("this is not a database, but long enough to be read as a header".utf8).write(to: url)
        let second = try SQLiteOutboxStore.openRecovering(url: url, clock: { Date(timeIntervalSince1970: 5) })
        let next = try await second.nextSeq(scope: "scope-a", lane: "chat")
        await second.close()
        let third = try SQLiteOutboxStore(url: url)
        let after = try await third.nextSeq(scope: "scope-a", lane: "chat")
        let newLane = try await third.nextSeq(scope: "scope-a", lane: "files")

        var receiver = TMLaneTracker(floor: used)
        XCTAssertNil(receiver.offer(seq: next, deadline: .max, now: 0).reject)
        XCTAssertEqual([next, after, newLane], [5001, 5002, 5001])
    }

    /// The app can end, or the disk be full, after the damaged file was moved and before the new one has its base.
    func testARecoveryThatWasCutShortIsFinishedAtTheNextOpen() async throws {
        let url = try file()
        try Data("moved aside".utf8).write(to: url.appendingPathExtension("corrupt-4000"))
        let store = try SQLiteOutboxStore.openRecovering(url: url, clock: { Date(timeIntervalSince1970: 5) })
        let first = try await store.nextSeq(scope: "scope-a", lane: "chat")
        await store.close()
        // Once a counter exists, a later open leaves them as they are.
        let later = try SQLiteOutboxStore.openRecovering(url: url, clock: { Date(timeIntervalSince1970: 9) })
        let next = try await later.nextSeq(scope: "scope-a", lane: "files")
        XCTAssertEqual([first, next], [5001, 5001])
    }

    func testADatabaseFromANewerVersionIsRefusedAndLeftAlone() async throws {
        let url = try file()
        let store = try SQLiteOutboxStore(url: url)
        try await store.db.execute("PRAGMA user_version = 99")
        await store.close()
        XCTAssertThrowsError(try SQLiteOutboxStore.openRecovering(url: url))
        XCTAssertTrue(FileManager.default.fileExists(atPath: url.path))
    }

    func testOpenOutboxPutsTheFileNextToTheInboxFile() async throws {
        let directory = try makeTempDirectory()
        let store = try InboxStoreLocation.openOutbox(directory: directory)
        try await store.put(outboxTestEntry(1))
        await store.close()
        XCTAssertTrue(
            FileManager.default.fileExists(atPath: directory.appendingPathComponent(InboxStoreLocation.outboxFileName).path))
    }
}
