import Foundation

/// Runs `operation` and gives up after `seconds`.
///
/// The caller resumes exactly once, with whichever of the result, the failure or the timeout comes first. A
/// timeout throws `TimeoutError`, cancels the operation and then runs `onTimeout`; it does not wait for an
/// operation that ignores cancellation. When the operation wins, the timer is cancelled. Cancelling the calling
/// task cancels the operation.
///
/// `onTimeout` runs in a fresh task that is not cancelled (the timer's own task is cancelled by then), so
/// cleanup that awaits, such as closing a connection, is not cut short. The caller does not wait for it.
///
/// An operation that succeeds after the caller was already resumed (it lost the race) hands its result to
/// `onLate`, so the result can be cleaned up instead of leaking.
///
/// `seconds` is clamped: NaN and negative values mean no time at all, huge or infinite values mean about 30 years.
func withTimeout<T: Sendable>(
    seconds: TimeInterval,
    onTimeout: @escaping @Sendable () async -> Void = {},
    onLate: @escaping @Sendable (T) async -> Void = { _ in },
    operation: @escaping @Sendable () async throws -> T
) async throws -> T {
    let race = TimeoutRace<T>()
    return try await withTaskCancellationHandler {
        try await withCheckedThrowingContinuation { continuation in
            race.begin(continuation)
            let op = Task {
                do {
                    let value = try await operation()
                    if !race.finish(.success(value)) {
                        await onLate(value)
                    }
                } catch {
                    race.finish(.failure(error))
                }
            }
            let timer = Task {
                try? await Task.sleep(nanoseconds: sleepNanoseconds(seconds))
                if !Task.isCancelled, race.finish(.failure(TimeoutError(seconds: seconds))) {
                    Task { await onTimeout() }
                }
            }
            race.attach(op: op, timer: timer)
        }
    } onCancel: {
        race.cancelOperation()
    }
}

/// `seconds` as nanoseconds for `Task.sleep`, clamped to 0 ... 1e9 s so the conversion cannot trap.
func sleepNanoseconds(_ seconds: TimeInterval) -> UInt64 {
    guard seconds > 0 else {
        return 0
    }
    return UInt64(min(seconds, 1_000_000_000) * 1_000_000_000)
}
