import Foundation
import XCTest

/// A child process for the kill tests: this test bundle run again under `xctest`, filtered to one test that
/// writes until it is killed. `xctest` is launched directly (found with `xcrun --find xctest`), so the PID
/// that gets the SIGKILL is the writer itself and not a launcher that would leave it behind as an orphan.
final class KillTestChild: @unchecked Sendable {
    private let process = Process()
    private let exited = ExitSignal()

    private init() {}

    /// Starts `test` (`Class/method`) of `bundle` as a child with `environment` added to this process's.
    /// Skips the calling test when `xctest` cannot be found.
    static func launch(test: String, bundle: Bundle, environment: [String: String]) async throws -> KillTestChild {
        guard let xctest = await xctestPath() else {
            throw XCTSkip("cannot resolve xctest with `xcrun --find xctest`")
        }
        let child = KillTestChild()
        child.process.executableURL = URL(fileURLWithPath: xctest)
        child.process.arguments = ["-XCTest", test, bundle.bundlePath]
        child.process.environment = ProcessInfo.processInfo.environment.merging(environment) { $1 }
        child.process.standardOutput = FileHandle.nullDevice
        child.process.standardError = FileHandle.nullDevice
        child.process.terminationHandler = { [exited = child.exited] _ in exited.fire() }
        try child.process.run()
        return child
    }

    var isRunning: Bool {
        !exited.isFired
    }

    /// Sends SIGKILL (a no-op if the child already ended) and waits up to `timeout` seconds for it to be reaped.
    /// Returns false when it is not.
    @discardableResult
    func killAndWait(timeout: TimeInterval = 10) async -> Bool {
        if isRunning {
            kill(process.processIdentifier, SIGKILL)
        }
        return await exited.wait(timeout: timeout)
    }

    private static func xctestPath() async -> String? {
        let finder = Process()
        finder.executableURL = URL(fileURLWithPath: "/usr/bin/xcrun")
        finder.arguments = ["--find", "xctest"]
        let output = Pipe()
        finder.standardOutput = output
        finder.standardError = FileHandle.nullDevice
        let ended = ExitSignal()
        finder.terminationHandler = { _ in ended.fire() }
        guard (try? finder.run()) != nil else {
            return nil
        }
        guard await ended.wait(timeout: 10), finder.terminationStatus == 0 else {
            if finder.isRunning {
                finder.terminate()
            }
            return nil
        }
        let text = String(decoding: output.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
        let path = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return FileManager.default.isExecutableFile(atPath: path) ? path : nil
    }
}
