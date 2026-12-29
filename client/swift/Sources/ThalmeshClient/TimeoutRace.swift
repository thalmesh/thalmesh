import Foundation

/// The first-wins state shared by the caller, the operation and the timer.
final class TimeoutRace<T: Sendable>: @unchecked Sendable {
    private let lock = NSLock()
    private var continuation: CheckedContinuation<T, Error>?
    private var op: Task<Void, Never>?
    private var timer: Task<Void, Never>?
    private var finished = false
    private var cancelled = false

    func begin(_ continuation: CheckedContinuation<T, Error>) {
        lock.lock()
        self.continuation = continuation
        lock.unlock()
    }

    /// The tasks may already have finished the race, or the caller may already be cancelled.
    func attach(op: Task<Void, Never>, timer: Task<Void, Never>) {
        lock.lock()
        self.op = op
        self.timer = timer
        let stopOp = finished || cancelled
        let stopTimer = finished
        lock.unlock()
        if stopOp {
            op.cancel()
        }
        if stopTimer {
            timer.cancel()
        }
    }

    /// Resumes the caller if this is the first result; returns whether it was.
    @discardableResult
    func finish(_ result: Result<T, Error>) -> Bool {
        lock.lock()
        if finished {
            lock.unlock()
            return false
        }
        finished = true
        let waiting = continuation
        continuation = nil
        let tasks = [op, timer]
        lock.unlock()
        waiting?.resume(with: result)
        tasks.forEach { $0?.cancel() }
        return true
    }

    func cancelOperation() {
        lock.lock()
        cancelled = true
        let running = op
        lock.unlock()
        running?.cancel()
    }
}
