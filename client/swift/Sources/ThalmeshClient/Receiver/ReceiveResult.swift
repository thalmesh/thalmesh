import Foundation

/// What became of one received envelope.
public enum ReceiveResult: Equatable, Sendable {
    /// Filed and handed to the app.
    case delivered
    /// Filed on an ordered lane, waiting for an earlier seq.
    case held
    /// Already filed (or its seq already waits): not handed over twice.
    case duplicate
    /// Filed, but its kind is not one this version knows, so the app does not see it.
    case unknownKind
    /// An end-to-end ack, passed to the `AckSink`.
    case ack
    /// Refused.
    case dropped(DropReason)

    /// The name used in counters.
    public var name: String {
        switch self {
        case .delivered: return "delivered"
        case .held: return "held"
        case .duplicate: return "duplicate"
        case .unknownKind: return "unknownKind"
        case .ack: return "ack"
        case .dropped(let reason): return "dropped.\(reason.name)"
        }
    }

    /// Whether the sender should get an end-to-end ack: exactly for delivered, held, duplicate and unknown kind.
    public var wantsAck: Bool {
        switch self {
        case .delivered, .held, .duplicate, .unknownKind: return true
        case .ack, .dropped: return false
        }
    }
}
