import Foundation

/// An operation did not finish within its time limit.
struct TimeoutError: Error, Equatable, CustomStringConvertible {
    let seconds: TimeInterval

    var description: String {
        "timed out after \(seconds) s"
    }
}
