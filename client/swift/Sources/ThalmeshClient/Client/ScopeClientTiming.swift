import Foundation

/// How often a `ScopeClient` does its periodic work, all in milliseconds.
public struct ScopeClientTiming: Sendable {
    /// Between ack flushes and receiver ticks.
    public var step: Int64
    /// Between resend passes of the outbox.
    public var resend: Int64
    /// Between attempts to move an idle link to a more preferred hub.
    public var returnHome: Int64
    /// The wait after the first failed connect or fetch; it doubles with each further failure.
    public var backoffFirst: Int64
    /// The longest wait between attempts.
    public var backoffMax: Int64

    /// A hub message that was delivered this many times is acked even when the receiver could not file it, so
    /// a message that always fails to file does not come back forever.
    public var maxRedeliveries: UInt64

    /// The defaults suit an app in the foreground. Every interval is raised to at least 1 ms. The periodic
    /// step (acks, tick, resend, return home) runs once per fetch turn, so when the mailbox is idle it runs
    /// about every `fetchExpires` of the transport, whatever the intervals say; they only set a lower bound.
    public init(
        step: Int64 = 1000,
        resend: Int64 = 60_000,
        returnHome: Int64 = 30_000,
        backoffFirst: Int64 = 1000,
        backoffMax: Int64 = 30_000,
        maxRedeliveries: UInt64 = 5
    ) {
        self.step = max(step, 1)
        self.resend = max(resend, 1)
        self.returnHome = max(returnHome, 1)
        self.backoffFirst = max(backoffFirst, 1)
        self.backoffMax = max(backoffMax, 1)
        self.maxRedeliveries = maxRedeliveries
    }

    /// The wait after `failures` failures in a row (at least 1).
    func backoff(afterFailures failures: Int) -> Int64 {
        let doublings = min(max(failures - 1, 0), 20)
        return min(backoffFirst << Int64(doublings), backoffMax)
    }
}
