import Foundation
import XCTest

@testable import ThalmeshClient

final class TimeoutTests: XCTestCase {
    private struct Boom: Error {}

    func testTheResultWinsAndTheTimerIsCancelled() async throws {
        let fired = Counter()
        let value = try await withTimeout(seconds: 0.3, onTimeout: { fired.increment() }) { 42 }
        XCTAssertEqual(value, 42)
        try await Task.sleep(nanoseconds: 600_000_000)
        XCTAssertEqual(fired.value, 0, "the timer still fired after the operation finished")
    }

    func testTheOperationsErrorPassesThrough() async {
        let fired = Counter()
        do {
            _ = try await withTimeout(seconds: 5, onTimeout: { fired.increment() }) { () -> Int in throw Boom() }
            XCTFail("no error")
        } catch {
            XCTAssertTrue(error is Boom)
        }
        XCTAssertEqual(fired.value, 0)
    }

    func testTheTimeoutFiresOnceAndCancelsTheOperation() async throws {
        let fired = Counter()
        let cancelled = Counter()
        let started = Date()
        do {
            _ = try await withTimeout(seconds: 0.2, onTimeout: { fired.increment() }) { () -> Int in
                do {
                    try await Task.sleep(nanoseconds: 30_000_000_000)
                } catch {
                    cancelled.increment()
                    throw error
                }
                return 1
            }
            XCTFail("no timeout")
        } catch let error as TimeoutError {
            XCTAssertEqual(error.seconds, 0.2)
        }
        XCTAssertLessThan(Date().timeIntervalSince(started), 2)
        try await Task.sleep(nanoseconds: 300_000_000)
        XCTAssertEqual(fired.value, 1)
        XCTAssertEqual(cancelled.value, 1)
    }

    func testItDoesNotWaitForAnOperationThatIgnoresCancellation() async {
        let started = Date()
        do {
            _ = try await withTimeout(seconds: 0.2) { () -> Int in
                await withCheckedContinuation { continuation in
                    DispatchQueue.global().asyncAfter(deadline: .now() + 2) { continuation.resume(returning: 1) }
                }
            }
            XCTFail("no timeout")
        } catch {
            XCTAssertTrue(error is TimeoutError)
        }
        XCTAssertLessThan(Date().timeIntervalSince(started), 1.5)
    }

    func testCancellingTheCallerCancelsTheOperation() async throws {
        let sawCancel = Counter()
        let caller = Task { () -> Int in
            try await withTimeout(seconds: 30) {
                do {
                    try await Task.sleep(nanoseconds: 30_000_000_000)
                } catch {
                    sawCancel.increment()
                    throw error
                }
                return 1
            }
        }
        try await Task.sleep(nanoseconds: 200_000_000)
        let started = Date()
        caller.cancel()
        do {
            _ = try await caller.value
            XCTFail("finished")
        } catch {
            XCTAssertTrue(error is CancellationError, "got \(error)")
        }
        XCTAssertLessThan(Date().timeIntervalSince(started), 2)
        XCTAssertEqual(sawCancel.value, 1)
    }

    func testAnAlreadyCancelledCallerStillResumesOnce() async {
        let caller = Task { () -> Int in
            while !Task.isCancelled {
                await Task.yield()
            }
            return try await withTimeout(seconds: 30) {
                try await Task.sleep(nanoseconds: 30_000_000_000)
                return 1
            }
        }
        caller.cancel()
        do {
            _ = try await caller.value
            XCTFail("finished")
        } catch {
            XCTAssertTrue(error is CancellationError, "got \(error)")
        }
    }

    func testOnTimeoutRunsInATaskThatIsNotCancelled() async throws {
        let sawCancelled = Counter()
        let ran = Counter()
        do {
            _ = try await withTimeout(
                seconds: 0.1,
                onTimeout: {
                    try? await Task.sleep(nanoseconds: 10_000_000)
                    if Task.isCancelled {
                        sawCancelled.increment()
                    }
                    ran.increment()
                }
            ) { () -> Int in
                try await Task.sleep(nanoseconds: 30_000_000_000)
                return 1
            }
            XCTFail("no timeout")
        } catch is TimeoutError {}
        try await Task.sleep(nanoseconds: 300_000_000)
        XCTAssertEqual(ran.value, 1)
        XCTAssertEqual(sawCancelled.value, 0)
    }

    func testOddDurationsAreClampedNotTrapped() async throws {
        XCTAssertEqual(sleepNanoseconds(.nan), 0)
        XCTAssertEqual(sleepNanoseconds(-5), 0)
        XCTAssertEqual(sleepNanoseconds(1.5), 1_500_000_000)
        XCTAssertEqual(sleepNanoseconds(.infinity), 1_000_000_000_000_000_000)
        XCTAssertEqual(sleepNanoseconds(1e300), 1_000_000_000_000_000_000)
        let value = try await withTimeout(seconds: .infinity) { 7 }
        XCTAssertEqual(value, 7)
        do {
            _ = try await withTimeout(seconds: .nan) { () -> Int in
                try await Task.sleep(nanoseconds: 30_000_000_000)
                return 1
            }
            XCTFail("NaN did not time out")
        } catch is TimeoutError {}
    }
}
