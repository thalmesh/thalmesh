import Foundation

/// A one-shot signal a test can await with a timeout, without blocking a cooperative thread.
final class ExitSignal: @unchecked Sendable {
    private let lock = NSLock()
    private var fired = false
    private var waiters: [UUID: CheckedContinuation<Bool, Never>] = [:]

    var isFired: Bool {
        lock.withLock { fired }
    }

    /// Releases every waiter with true; later waits return at once.
    func fire() {
        let pending = lock.withLock {
            fired = true
            let all = waiters
            waiters = [:]
            return all
        }
        pending.values.forEach { $0.resume(returning: true) }
    }

    /// True once fired; false after `timeout` seconds.
    func wait(timeout: TimeInterval) async -> Bool {
        await withCheckedContinuation { (continuation: CheckedContinuation<Bool, Never>) in
            let id = UUID()
            let already = lock.withLock {
                if fired {
                    return true
                }
                waiters[id] = continuation
                return false
            }
            if already {
                continuation.resume(returning: true)
                return
            }
            DispatchQueue.global().asyncAfter(deadline: .now() + timeout) {
                self.lock.withLock { self.waiters.removeValue(forKey: id) }?.resume(returning: false)
            }
        }
    }
}
