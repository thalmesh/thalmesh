import XCTest

@testable import ThalmeshClient

/// Put entries survive a kill. Like `SQLiteKillTests`: the test runs this test bundle again as a child process
/// that puts entries as fast as it can and records each number only after `put` returned; the parent kills it
/// with SIGKILL (no close, no checkpoint), reopens the file and checks that every recorded entry is there with
/// the same bytes and message id. As there, this proves atomicity and WAL recovery, not fsync.
final class SQLiteOutboxKillTests: XCTestCase {
    private static let directoryVariable = "THALMESH_OUTBOX_KILL_CHILD_DIR"

    func testPutEntriesSurviveAKillMidWrite() async throws {
        let target = Int.random(in: 50...500)
        let directory = try makeTempDirectory()
        let acks = directory.appendingPathComponent("acks.txt")
        let child = try await KillTestChild.launch(
            test: "SQLiteOutboxKillTests/testChildPutsThenDies", bundle: Bundle(for: Self.self),
            environment: [Self.directoryVariable: directory.path])
        addTeardownBlock { await child.killAndWait() }
        let deadline = Date().addingTimeInterval(60)
        while acknowledged(acks).count < target {
            XCTAssertTrue(child.isRunning && Date() < deadline, "the child did not put \(target) entries in time")
            guard child.isRunning, Date() < deadline else {
                return
            }
            try await Task.sleep(nanoseconds: 20_000_000)
        }
        let gone = await child.killAndWait()
        XCTAssertTrue(gone, "the child is still alive after SIGKILL")
        guard gone else {
            return
        }
        let put = acknowledged(acks)
        let store = try SQLiteOutboxStore(url: directory.appendingPathComponent("outbox.sqlite"))
        for number in put.compactMap({ Int($0) }) {
            let found = try await store.entry(scope: "scope-a", envelopeID: outboxTestID(number))
            let expected = outboxTestEntry(number)
            XCTAssertEqual(found, expected, "entry \(number) was acknowledged as put but differs after the kill")
            XCTAssertEqual(found?.payload, expected.payload)
            XCTAssertEqual(found?.messageID, expected.messageID)
        }
        await store.close()
    }

    /// The child half: puts entries until it is killed. Does nothing unless the parent started it.
    func testChildPutsThenDies() async throws {
        guard let path = ProcessInfo.processInfo.environment[Self.directoryVariable] else {
            throw XCTSkip("only runs as the child of the kill test")
        }
        let directory = URL(fileURLWithPath: path)
        let store = try SQLiteOutboxStore(url: directory.appendingPathComponent("outbox.sqlite"))
        FileManager.default.createFile(atPath: directory.appendingPathComponent("acks.txt").path, contents: nil)
        let log = try FileHandle(forWritingTo: directory.appendingPathComponent("acks.txt"))
        for number in 0..<100_000 {
            try await store.put(outboxTestEntry(number))
            try log.write(contentsOf: Data("\(number)\n".utf8))
        }
    }

    private func acknowledged(_ file: URL) -> [String] {
        let text = (try? String(contentsOf: file, encoding: .utf8)) ?? ""
        // The last line may be half written when the child dies; only complete lines count.
        return Array(text.components(separatedBy: "\n").dropLast())
    }
}
