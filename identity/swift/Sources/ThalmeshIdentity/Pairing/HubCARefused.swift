/// A hub CA that is not PEM made only of CA certificates; `reason` says what was wrong.
public struct HubCARefused: Error, Equatable, Sendable {
    public let reason: String
}
