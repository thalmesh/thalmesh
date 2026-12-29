import Foundation
import ThalmeshMessaging

extension Roster {
    /// Checks a LeaseRecord (contracts 3.3): signed by the identity key of
    /// the valid node it names as holder, in this scope, for a role that
    /// node's record allows. Which lease wins is the hub service's protocol.
    public func verifyLease(_ sr: TMSignedRecord) throws -> TMLeaseRecord {
        guard sr.type == .lease,
              let lease = try? TMLeaseRecord(serializedBytes: sr.record),
              lease.scope == scope,
              let node = nodes[lease.holderNode],
              RosterRecord.verified(sr, by: node.publicKey),
              node.record.rolesAllowed.contains(lease.role)
        else {
            throw IdentityError.lease
        }
        return lease
    }
}
