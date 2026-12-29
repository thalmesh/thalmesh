import Foundation
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient
@testable import ThalmeshIdentity

/// Roster pull and put over the hub service API (contracts 3.3), against a fake transport.
final class HubRosterTests: XCTestCase {
    private let root = SoftwareSigner()
    private let admin = SoftwareSigner()

    private var rootKey: RootKey {
        RootKey(scope: "scope-a", publicKey: root.publicKey)
    }

    private func scopeRecords() throws -> [TMSignedRecord] {
        let root = root
        let admin = admin
        return [
            try RosterRecord.sign(signer: root, type: .scope, message: TMScopeRecord.with {
                $0.scope = "scope-a"
                $0.rootPublicKey = root.publicKey.sec1
                $0.version = 1
            }),
            try RosterRecord.sign(signer: root, type: .admin, message: TMAdminRecord.with {
                $0.scope = "scope-a"
                $0.adminPublicKey = admin.publicKey.sec1
                $0.keyID = admin.publicKey.keyID.bytes
            }),
        ]
    }

    private func chunk(_ records: [TMSignedRecord], revision: UInt64, more: Bool) throws -> Data {
        try TMRosterChunk.with {
            $0.records = records
            $0.revision = revision
            $0.more = more
        }.serializedData()
    }

    func testPullJoinsChunksAndAsksAfterTheLastRevision() async throws {
        let records = try scopeRecords()
        let first = try chunk([records[0]], revision: 7, more: true)
        let second = try chunk([records[1]], revision: 9, more: false)
        let seen = Box<[UInt64]>([])
        let transport = FakeTransport()
        await transport.setRequestHandler { subject, payload in
            XCTAssertEqual(subject, "scope-a.hub.roster.get")
            let after = try TMRosterGet(serializedBytes: payload).afterRevision
            seen.value.append(after)
            return after == 0 ? first : second
        }
        let pull = try await HubRoster(transport: transport, root: rootKey).pull()
        XCTAssertEqual(seen.value, [0, 7])
        XCTAssertEqual(pull.revision, 9)
        XCTAssertTrue(pull.roster.isAdmin(admin.publicKey.keyID))
        XCTAssertTrue(pull.rejected.isEmpty)
    }

    func testPullListsRecordsTheRootDidNotSign() async throws {
        let forger = SoftwareSigner()
        var records = try scopeRecords()
        records.append(try RosterRecord.sign(signer: forger, type: .admin, message: TMAdminRecord.with {
            $0.scope = "scope-a"
            $0.adminPublicKey = forger.publicKey.sec1
            $0.keyID = forger.publicKey.keyID.bytes
        }))
        let reply = try chunk(records, revision: 1, more: false)
        let transport = FakeTransport()
        await transport.setRequestHandler { _, _ in reply }
        let pull = try await HubRoster(transport: transport, root: rootKey).pull()
        XCTAssertFalse(pull.roster.isAdmin(forger.publicKey.keyID))
        XCTAssertEqual(pull.rejected.map(\.index), [2])
    }

    func testPullGivesUpAfterTooManyChunks() async throws {
        let transport = FakeTransport()
        await transport.setRequestHandler { _, payload in
            let after = try TMRosterGet(serializedBytes: payload).afterRevision
            return try TMRosterChunk.with {
                $0.revision = after + 1
                $0.more = true
            }.serializedData()
        }
        do {
            _ = try await HubRoster(transport: transport, root: rootKey).pull()
            XCTFail("expected rosterIncomplete")
        } catch ThalmeshClientError.rosterIncomplete(let text) {
            XCTAssertTrue(text.contains("\(HubRoster.maxChunks)"))
        }
    }

    func testPullStopsWhenTheRevisionDoesNotAdvance() async throws {
        let reply = try chunk([], revision: 5, more: true)
        let calls = Box(0)
        let transport = FakeTransport()
        await transport.setRequestHandler { _, _ in
            calls.value += 1
            return reply
        }
        do {
            _ = try await HubRoster(transport: transport, root: rootKey).pull()
            XCTFail("expected rosterIncomplete")
        } catch ThalmeshClientError.rosterIncomplete(let text) {
            XCTAssertTrue(text.contains("did not advance"))
        }
        XCTAssertEqual(calls.value, 2)
    }

    func testPullRefusesAnOversizedChunk() async throws {
        let reply = Data(count: HubRoster.maxChunkBytes + 1)
        let transport = FakeTransport()
        await transport.setRequestHandler { _, _ in reply }
        do {
            _ = try await HubRoster(transport: transport, root: rootKey).pull()
            XCTFail("expected rosterIncomplete")
        } catch ThalmeshClientError.rosterIncomplete {
        }
    }

    func testCancellingAPullThrowsCancellation() async throws {
        let transport = FakeTransport()
        await transport.setRequestHandler { _, _ in
            try await Task.sleep(nanoseconds: 5_000_000_000)
            return Data()
        }
        let roster = HubRoster(transport: transport, root: rootKey)
        let task = Task { try await roster.pull() }
        try await Task.sleep(nanoseconds: 50_000_000)
        task.cancel()
        do {
            _ = try await task.value
            XCTFail("expected CancellationError")
        } catch is CancellationError {
        }
    }

    func testEvaluateJoinsThePullsOfSeveralHubs() async throws {
        let records = try scopeRecords()
        let roster = HubRoster(transport: FakeTransport(), root: rootKey)
        let first = roster.evaluate([records[0]], now: 0)
        let second = roster.evaluate([records[1]], now: 0)
        XCTAssertFalse(first.roster.isAdmin(admin.publicKey.keyID))
        let union = roster.evaluate(first.records + second.records, now: 0)
        XCTAssertTrue(union.roster.isAdmin(admin.publicKey.keyID))
    }

    func testThePublisherTakesSupersededAsPublished() async throws {
        let record = try scopeRecords()[0]
        let reason = Box("superseded")
        let transport = FakeTransport()
        await transport.setRequestHandler { _, _ in
            try TMPutResult.with { $0.reason = reason.value }.serializedData()
        }
        let publisher: any AsyncEpochKeyPublisher = HubRoster(transport: transport, root: rootKey)
        try await publisher.publish(record)
        reason.value = "too large"
        do {
            try await publisher.publish(record)
            XCTFail("expected rosterPutRefused")
        } catch ThalmeshClientError.rosterPutRefused(let text) {
            XCTAssertEqual(text, "too large")
        }
    }

    func testPullGivesUpAfterTheTimeLimit() async throws {
        let transport = FakeTransport()
        await transport.setRequestHandler { _, _ in
            try await Task.sleep(nanoseconds: 5_000_000_000)
            return Data()
        }
        let roster = HubRoster(transport: transport, root: rootKey, pullLimit: 0.1)
        do {
            _ = try await roster.pull()
            XCTFail("expected rosterIncomplete")
        } catch ThalmeshClientError.rosterIncomplete {
        }
    }

    func testPullWithoutAHubServiceThrowsNoResponders() async throws {
        do {
            _ = try await HubRoster(transport: FakeTransport(), root: rootKey).pull()
            XCTFail("expected noResponders")
        } catch ThalmeshClientError.noResponders(let subject) {
            XCTAssertEqual(subject, "scope-a.hub.roster.get")
        }
    }

    func testPutSendsTheRecordAndThrowsTheHubsReason() async throws {
        let record = try scopeRecords()[0]
        let accept = Box(true)
        let sent = Box<[TMSignedRecord]>([])
        let transport = FakeTransport()
        await transport.setRequestHandler { subject, payload in
            XCTAssertEqual(subject, "scope-a.hub.roster.put")
            sent.value.append(try TMSignedRecord(serializedBytes: payload))
            return try TMPutResult.with {
                $0.ok = accept.value
                $0.reason = accept.value ? "" : "stale"
            }.serializedData()
        }
        let roster = HubRoster(transport: transport, root: rootKey)
        try await roster.put(record)
        accept.value = false
        do {
            try await roster.put(record)
            XCTFail("expected rosterPutRefused")
        } catch ThalmeshClientError.rosterPutRefused(let reason) {
            XCTAssertEqual(reason, "stale")
        }
        XCTAssertEqual(sent.value, [record, record])
    }
}

/// A mutable value the fake transport's handler can write from its own task.
private final class Box<Value>: @unchecked Sendable {
    private let lock = NSLock()
    private var stored: Value

    init(_ value: Value) {
        stored = value
    }

    var value: Value {
        get { lock.withLock { stored } }
        set { lock.withLock { stored = newValue } }
    }
}
