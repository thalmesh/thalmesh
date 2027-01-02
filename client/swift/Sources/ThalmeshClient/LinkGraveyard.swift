import Foundation

/// Keeps hold of objects that must not be freed yet.
///
/// nats.swift 0.5.0 aborts debug builds when a client with a pending ping, flush or close is freed (SwiftNIO's
/// leaked-promise check). A link whose close timed out, or that was given up without a flush, is parked here
/// instead. At most `limit` are kept; the
/// oldest are let go beyond that.
final class LinkGraveyard: @unchecked Sendable {
    /// The graveyard the hub links use.
    static let shared = LinkGraveyard()

    private let lock = NSLock()
    private let limit: Int
    private var kept: [AnyObject] = []

    init(limit: Int = 32) {
        self.limit = limit
    }

    /// Number of parked objects.
    var count: Int {
        lock.lock()
        defer { lock.unlock() }
        return kept.count
    }

    /// Parks `object`, dropping the oldest ones beyond the limit.
    func keep(_ object: AnyObject) {
        lock.lock()
        defer { lock.unlock() }
        kept.append(object)
        if kept.count > limit {
            kept.removeFirst(kept.count - limit)
        }
    }
}
