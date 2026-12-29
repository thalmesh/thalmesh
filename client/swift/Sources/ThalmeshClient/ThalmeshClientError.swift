import Foundation

/// Errors of the client library.
public enum ThalmeshClientError: Error, Equatable, LocalizedError {
    /// The configuration is unusable; the text says why.
    case invalidConfig(String)
    /// No hub of the scope could be opened. `cause` describes the last error seen, for example a TLS or CA failure.
    case noHubReachable(scope: String, cause: String?)
    /// There is no link to a hub (never connected, dropped, or closed). Call `connect()` again.
    case notConnected
    /// The durable consumer does not exist on the hub and creating it is switched off.
    case consumerMissing(String)
    /// The scope file could not be read or parsed.
    case invalidScopeFile(String)
    /// The scope file names a CA file that does not exist.
    case caFileMissing(URL)
    /// The hub answered "no responders": it is up, but nothing serves the subject (the hub service is missing).
    case noResponders(subject: String)
    /// A request got no reply in time; the link is kept (the service may be slow while the hub is fine).
    case requestTimedOut(subject: String)
    /// The hub refused the request's reply inbox subscription. (A refused publish ends as `requestTimedOut`.)
    case permissionDenied(subject: String)
    /// A roster pull stopped before the hub said it was done (too many chunks, or too long); the text says which.
    case rosterIncomplete(String)
    /// The hub service refused a roster record; `reason` is its free text.
    case rosterPutRefused(reason: String)

    public var errorDescription: String? {
        switch self {
        case .invalidConfig(let text):
            return text
        case .noHubReachable(let scope, let cause):
            return "no hub of scope \(scope) is reachable" + (cause.map { ": \($0)" } ?? "")
        case .notConnected:
            return "not connected to a hub"
        case .consumerMissing(let name):
            return "consumer \(name) does not exist on the hub"
        case .invalidScopeFile(let text):
            return "invalid scope file: \(text)"
        case .caFileMissing(let url):
            return "CA file \(url.path) does not exist"
        case .noResponders(let subject):
            return "no hub service answers on \(subject)"
        case .requestTimedOut(let subject):
            return "no reply on \(subject) in time"
        case .permissionDenied(let subject):
            return "not allowed to send to \(subject)"
        case .rosterIncomplete(let text):
            return "roster pull incomplete: \(text)"
        case .rosterPutRefused(let reason):
            return "hub refused the roster record" + (reason.isEmpty ? "" : ": \(reason)")
        }
    }
}
