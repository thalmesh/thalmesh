import Foundation

/// The receiver rule (envelope.proto) an envelope breaks.
public struct RuleError: Error, Equatable, CustomStringConvertible {
    public let rule: Int
    public let message: String

    public var description: String {
        "receiver rule \(rule): \(message)"
    }
}
