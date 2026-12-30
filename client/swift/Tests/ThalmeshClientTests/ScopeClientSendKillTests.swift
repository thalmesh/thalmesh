import Foundation
import ThalmeshMessaging
import XCTest

@testable import ThalmeshClient

/// A message handed to `ScopeClient.send` survives a kill while the client still connects. Like
/// `SQLiteOutboxKillTests`, the test runs this bundle again as a child: it sends over a transport whose connect
/// never returns, and the parent kills it with SIGKILL once the connect is under way.
final class ScopeClientSendKillTests: XCTestCase {
    private static let directoryVariable = "THALMESH_SEND_KILL_CHILD_DIR"

    func testAMessageSurvivesAKillDuringTheConnectAndGoesOutAfterTheRestart() async throws {
        let directory = try makeTempDirectory()
        let child = try await KillTestChild.launch(
            test: "ScopeClientSendKillTests/testChildSendsAndHangsInTheConnect", bundle: Bundle(for: Self.self),
            environment: [Self.directoryVariable: directory.path])
        addTeardownBlock { await child.killAndWait() }
        let deadline = Date().addingTimeInterval(60)
        while !FileManager.default.fileExists(atPath: connecting(directory).path) {
            guard child.isRunning, Date() < deadline else {
                return XCTFail("the child did not start to connect in time")
            }
            try await Task.sleep(nanoseconds: 20_000_000)
        }
        let gone = await child.killAndWait()
        guard gone else {
            return XCTFail("the child is still alive after SIGKILL")
        }

        let store = try SQLiteOutboxStore(url: directory.appendingPathComponent("outbox.sqlite"))
        let filed = try await store.entries(scope: "scope-a")
        XCTAssertEqual(filed.count, 1, "the message was lost with the process")
        let f = try ScopeClientFixture(outboxStore: store)
        await f.client.start()
        let sent = await f.eventually { await f.transport.published.count == 1 }
        XCTAssertTrue(sent, "the restarted client sends it at once, without waiting for a resend interval")
        let published = await f.transport.published
        XCTAssertEqual(published.first?.payload, filed.first?.payload)
        await f.client.stop()
        await store.close()
    }

    /// The child half: never gets past the connect. Does nothing unless the parent started it.
    func testChildSendsAndHangsInTheConnect() async throws {
        guard let path = ProcessInfo.processInfo.environment[Self.directoryVariable] else {
            throw XCTSkip("only runs as the child of the kill test")
        }
        let directory = URL(fileURLWithPath: path)
        let store = try SQLiteOutboxStore(url: directory.appendingPathComponent("outbox.sqlite"))
        let f = try ScopeClientFixture(outboxStore: store)
        let marker = connecting(directory)
        await f.transport.setConnectHook {
            FileManager.default.createFile(atPath: marker.path, contents: nil)
            try? await Task.sleep(nanoseconds: 120_000_000_000)
        }
        let body = TMBody.with {
            $0.kind = TMKinds.tabSay
            $0.lane = "chat"
            $0.payload = Data(count: 10)
        }
        _ = try await f.client.send(body, to: "node-a")
    }

    private func connecting(_ directory: URL) -> URL {
        directory.appendingPathComponent("connecting")
    }
}
