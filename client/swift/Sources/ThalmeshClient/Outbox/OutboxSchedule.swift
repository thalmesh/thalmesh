import Foundation

/// How a publish moves an entry's resend schedule.
public enum OutboxSchedule: Equatable, Sendable {
    /// The wait starts over with this interval (a first publish, or a kick).
    case restart(Int64)
    /// The stored wait doubles, up to `cap`, but only if the entry's `lastSent` is still `observed`, the value
    /// the publisher saw before it published. Otherwise another publish (a kick or a concurrent resend) has
    /// rescheduled the entry meanwhile and that schedule stands, so a kick's restart is never overwritten by
    /// an older resend and one round of resends never doubles twice.
    case backOff(observed: Int64, cap: Int64)
}

extension OutboxEntry {
    /// The entry after a publish attempt at `now`: `attemptsDelta` more attempts (0 for a failed publish),
    /// and the schedule moved as `schedule` says. Stores apply this inside their atomic write.
    public func marked(lastSent now: Int64, schedule: OutboxSchedule, attemptsDelta: Int) -> OutboxEntry {
        var next = self
        next.attempts += attemptsDelta
        switch schedule {
        case .restart(let interval):
            next.lastSent = now
            next.interval = interval
        case .backOff(let observed, let cap):
            if lastSent == observed {
                next.lastSent = now
                next.interval = min(interval * 2, cap)
            }
        }
        return next
    }
}
