import Foundation
import ThalmeshIdentity

/// Why the receiver refused an envelope. A refused envelope is never acked end to end.
public enum DropReason: Equatable, Sendable {
    /// The inbox could not be restored yet.
    case restore
    /// The bytes are not an envelope, or the ack payload is not an ack.
    case malformed
    /// Receiver rule 1: schema_major is not 1.
    case schema
    /// Receiver rule 2: the subject, the header and this receiver do not name the same scope.
    case scope
    /// Receiver rules 3 to 6 (decryption, signature, signer, header binding) refused it.
    case open(RuleError)
    /// Rule 6: the destination is not this node's mailbox or one of its roles, or the subject disagrees with it.
    case destination
    /// sent_at is negative.
    case sentAt
    /// An ordered seq above `ReceiverLimits.maxSeq`; the lane goes on.
    case seq
    /// Rule 7: past its deadline plus the skew.
    case expired
    /// Another copy of the same envelope is being filed right now.
    case inflight
    /// The inbox could not file it.
    case store
    /// The sender already has `ReceiverLimits.maxLanesPerSender` lanes.
    case lanes
    /// An ordered envelope with seq 0.
    case noSeq
    /// Ordered, and its seq is at or below the lane floor.
    case belowFloor
    /// Ordered, and its lane already holds `ReceiverLimits.maxWaitingPerLane` envelopes.
    case waiting
    /// The sender holds more than its quota of waiting Bodies.
    case quota
    /// A different envelope took this seq while this one was being filed.
    case duplicate

    /// Whether the drop came from a local, transient failure with nothing filed, so the hub message should be
    /// left unacked and delivered again: `restore` and `store`. Permanent refusals (a bad envelope, a rule
    /// broken) are never retryable: a redelivery would be refused again. Capacity drops (`lanes`, `waiting`,
    /// `quota`) are not retryable either: they could clear later, but redelivery would keep the message in the
    /// hub's pending window (`max_ack_pending`) and stall the mailbox, so the sender's resend has to retry.
    public var isRetryable: Bool {
        switch self {
        case .restore, .store: return true
        default: return false
        }
    }

    /// The name used in counters (`dropped.<name>`).
    public var name: String {
        switch self {
        case .restore: return "restore"
        case .malformed: return "malformed"
        case .schema: return "schema"
        case .scope: return "scope"
        case .open: return "open"
        case .destination: return "destination"
        case .sentAt: return "sent_at"
        case .seq: return "seq"
        case .expired: return "expired"
        case .inflight: return "inflight"
        case .store: return "store"
        case .lanes: return "lanes"
        case .noSeq: return "no_seq"
        case .belowFloor: return "below_floor"
        case .waiting: return "waiting"
        case .quota: return "quota"
        case .duplicate: return "duplicate"
        }
    }

    /// The reason for a rule the opener says the envelope broke: rules 1 and 2 keep their own names, 3 to 6 are
    /// `open` and keep the rule and its text.
    init(rule error: RuleError) {
        switch error.rule {
        case 1: self = .schema
        case 2: self = .scope
        default: self = .open(error)
        }
    }
}
