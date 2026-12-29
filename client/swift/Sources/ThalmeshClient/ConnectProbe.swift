import Foundation

/// Counts connect attempts, so a test can wait until one is under way instead of sleeping.
final class ConnectProbe: @unchecked Sendable {
    static let shared = ConnectProbe()

    private let lock = NSLock()
    private var count = 0

    /// The number of attempts started so far.
    var attempts: Int {
        lock.withLock { count }
    }

    func attempted() {
        lock.withLock { count += 1 }
    }
}
