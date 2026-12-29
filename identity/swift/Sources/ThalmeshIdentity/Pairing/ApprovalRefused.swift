import Foundation

/// Why an approver refuses a confirmed request (contracts 1.7).
public enum ApprovalRefused: Error, Equatable {
    /// The request is for another scope than the approver's roster.
    case otherScope
    /// The node id is enrolled and re-enrolment was not asked for.
    case nodeExists
    /// The identity key, mailbox or NATS user is held by another node or
    /// named by a revocation.
    case claimTaken
    /// A re-enrolment with the key that is already enrolled.
    case sameKey
}
