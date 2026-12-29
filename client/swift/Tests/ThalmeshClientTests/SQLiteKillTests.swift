import XCTest

@testable import ThalmeshClient

/// Filed entries survive a kill. The test runs this test bundle again as a child process that files entries
/// as fast as it can and records each key only after `file` returned; the parent kills it with SIGKILL (no
/// close, no checkpoint), reopens the file and checks that every recorded key is there.
///
/// SIGKILL ends the process but not the kernel: the page cache with everything the child wrote survives. So
/// this proves atomicity and WAL recovery (no half-written entry, no lost acknowledged one), not fsync; a
/// power cut is out of reach of a test.
final class SQLiteKillTests: XCTestCase {
    private static let directoryVariable = "THALMESH_KILL_CHILD_DIR"

    func testFiledEntriesSurviveAKillMidWrite() async throws {
        // A random count, so the kill lands in different phases of the child's work (new pages, WAL growth).
        let target = Int.random(in: 50...500)
        let directory = try makeTempDirectory()
        let acks = directory.appendingPathComponent("acks.txt")
        let child = try await KillTestChild.launch(
            test: "SQLiteKillTests/testChildFilesThenDies", bundle: Bundle(for: Self.self),
            environment: [Self.directoryVariable: directory.path])
        addTeardownBlock { await child.killAndWait() }
        let deadline = Date().addingTimeInterval(60)
        while acknowledged(acks).count < target {
            XCTAssertTrue(child.isRunning && Date() < deadline, "the child did not file \(target) entries in time")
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
        let filed = acknowledged(acks)
        let store = try SQLiteInboxStore(url: directory.appendingPathComponent("inbox.sqlite"))
        for key in filed {
            let known = try await store.contains(key)
            XCTAssertTrue(known, "\(key) was acknowledged as filed but is gone after the kill")
        }
        await store.close()
    }

    /// The child half: files entries until it is killed. Does nothing unless the parent started it.
    func testChildFilesThenDies() async throws {
        guard let path = ProcessInfo.processInfo.environment[Self.directoryVariable] else {
            throw XCTSkip("only runs as the child of the kill test")
        }
        let directory = URL(fileURLWithPath: path)
        let store = try SQLiteInboxStore(url: directory.appendingPathComponent("inbox.sqlite"))
        let log = try FileHandle(forWritingTo: try createFile(directory.appendingPathComponent("acks.txt")))
        for index in 0..<100_000 {
            let key = "key-\(index)"
            _ = try await store.file(sqliteTestEntry(key, seq: UInt64(index)))
            try log.write(contentsOf: Data("\(key)\n".utf8))
        }
    }

    private func acknowledged(_ file: URL) -> [String] {
        let text = (try? String(contentsOf: file, encoding: .utf8)) ?? ""
        // The last line may be half written when the child dies; only complete lines count.
        return Array(text.components(separatedBy: "\n").dropLast())
    }

    private func createFile(_ url: URL) throws -> URL {
        FileManager.default.createFile(atPath: url.path, contents: nil)
        return url
    }
}
