import XCTest
import ThalmeshMessaging

@testable import ThalmeshIdentity

private final class MemoryStore: EpochKeyStore {
    var keys: [EpochKey] = []
    var unreadable: [any Error] = []

    func list() throws -> (keys: [EpochKey], unreadable: [any Error]) {
        (keys, unreadable)
    }

    func save(_ key: EpochKey) throws {
        keys.append(key)
    }

    func markSuperseded(_ id: KeyID, atUnixMs: Int64) throws {
        keys = keys.map { $0.id == id ? $0.superseded(at: atUnixMs) : $0 }
    }

    func delete(_ id: KeyID) throws {
        keys.removeAll { $0.id == id }
    }
}

private final class Recorder: EpochKeyPublisher {
    struct Down: Error {}
    var published: [TMSignedRecord] = []
    var failing = false

    func publish(_ record: TMSignedRecord) throws {
        if failing {
            throw Down()
        }
        published.append(record)
    }
}

private final class AsyncRecorder: AsyncEpochKeyPublisher, @unchecked Sendable {
    struct Down: Error {}
    var published: [TMSignedRecord] = []
    var failing = false

    func publish(_ record: TMSignedRecord) async throws {
        await Task.yield()
        if failing {
            throw Down()
        }
        published.append(record)
    }
}

/// Rotation in the order of contracts 1.3: save, publish, then supersede, then delete.
final class RotateTests: XCTestCase {
    private let hour: Int64 = 3_600_000
    private let now: Int64 = 1_800_000_000_000
    private let signer = SoftwareSigner()

    private func rotate(_ store: MemoryStore, _ pub: Recorder, at t: Int64) throws -> RotationResult {
        try EpochRotation.rotate(
            store: store, signer: signer, scope: "scope-a", nodeID: "app-1", publisher: pub, now: t,
            intervalMs: EpochRotation.appIntervalMs)
    }

    func testFirstRotationGeneratesSavesAndPublishes() throws {
        let store = MemoryStore(), pub = Recorder()
        let res = try rotate(store, pub, at: now)
        XCTAssertEqual(store.keys.map(\.id), [res.current.id])
        XCTAssertEqual(pub.published.count, 1)
        XCTAssertTrue(res.deleted.isEmpty)
    }

    func testNotDuePublishesTheNewestAgain() throws {
        let store = MemoryStore(), pub = Recorder()
        let first = try rotate(store, pub, at: now)
        let again = try rotate(store, pub, at: now + hour)
        XCTAssertEqual(again.current.id, first.current.id)
        XCTAssertEqual(pub.published.count, 2)
        XCTAssertEqual(store.keys.count, 1)
    }

    func testSupersededOnlyAfterASuccessfulPublish() throws {
        let store = MemoryStore(), pub = Recorder()
        let first = try rotate(store, pub, at: now)
        pub.failing = true
        XCTAssertThrowsError(try rotate(store, pub, at: now + 7 * hour))
        XCTAssertEqual(store.keys.count, 2, "the new key is saved before it is published")
        XCTAssertTrue(store.keys.allSatisfy { $0.supersededAtUnixMs == 0 })
        pub.failing = false
        let res = try rotate(store, pub, at: now + 8 * hour)
        XCTAssertNotEqual(res.current.id, first.current.id)
        XCTAssertEqual(store.keys.first { $0.id == first.current.id }?.supersededAtUnixMs, now + 8 * hour)
    }

    func testDeletesEightDaysAfterSupersededAndReportsUnreadable() throws {
        struct Bad: Error {}
        let store = MemoryStore(), pub = Recorder()
        let first = try rotate(store, pub, at: now)
        _ = try rotate(store, pub, at: now + 7 * hour)
        store.unreadable = [Bad()]
        let early = try rotate(store, pub, at: now + 7 * hour + 8 * 24 * hour - 1)
        XCTAssertTrue(early.deleted.isEmpty)
        XCTAssertEqual(early.unreadable.count, 1)
        let late = try rotate(store, pub, at: now + 7 * hour + 8 * 24 * hour)
        XCTAssertTrue(late.deleted.contains(first.current.id))
        XCTAssertFalse(store.keys.contains { $0.id == first.current.id })
    }

    func testAsyncRotateSupersedesOnlyAfterASuccessfulPublish() async throws {
        let store = MemoryStore(), pub = AsyncRecorder()
        let first = try await EpochRotation.rotate(
            store: store, signer: signer, scope: "scope-a", nodeID: "app-1", publisher: pub, now: now,
            intervalMs: EpochRotation.appIntervalMs)
        pub.failing = true
        do {
            _ = try await EpochRotation.rotate(
                store: store, signer: signer, scope: "scope-a", nodeID: "app-1", publisher: pub, now: now + 7 * hour,
                intervalMs: EpochRotation.appIntervalMs)
            XCTFail("expected the publish to fail")
        } catch is AsyncRecorder.Down {
        }
        XCTAssertEqual(store.keys.count, 2)
        XCTAssertTrue(store.keys.allSatisfy { $0.supersededAtUnixMs == 0 })
        pub.failing = false
        let res = try await EpochRotation.rotate(
            store: store, signer: signer, scope: "scope-a", nodeID: "app-1", publisher: pub, now: now + 8 * hour,
            intervalMs: EpochRotation.appIntervalMs)
        XCTAssertNotEqual(res.current.id, first.current.id)
        XCTAssertEqual(pub.published.count, 2)
        XCTAssertEqual(store.keys.first { $0.id == first.current.id }?.supersededAtUnixMs, now + 8 * hour)
    }
}
