import CryptoKit
import Foundation
import ThalmeshMessaging

/// The commitment and the six-digit code of the commit-then-reveal pairing
/// (contracts 1.7, SPEC 5). `R` is a serialized JoinRequest exactly as
/// transferred; it is never re-encoded.
public enum PairingCode {
    /// Context of the commitment.
    public static let commitContext = "thalmesh.v1.join-commit"
    /// Context of the code.
    public static let sasContext = "thalmesh.v1.SAS"
    /// Length of device_nonce and approver_nonce.
    public static let nonceLength = 16

    /// `C = SHA-256("thalmesh.v1.join-commit" || 0x00 || R)`.
    public static func commitment(request r: Data) -> Data {
        hash(context: commitContext, message: r)
    }

    /// The six digits both sides show:
    /// `u32be(SHA-256("thalmesh.v1.SAS" || 0x00 || R || approver_nonce || root_key_id || admin_key_id)[0:4]) mod 10^6`,
    /// zero-padded, over the challenge this side sent or received.
    public static func sas(request r: Data, challenge ch: TMJoinChallenge) -> String {
        let h = hash(context: sasContext, message: r + ch.approverNonce + ch.rootKeyID + ch.adminKeyID)
        let n = h.prefix(4).reduce(UInt32(0)) { $0 << 8 | UInt32($1) }
        return String(format: "%06d", n % 1_000_000)
    }

    /// Checks the lengths of a challenge's fields.
    static func checkChallenge(_ ch: TMJoinChallenge) throws {
        guard ch.approverNonce.count == nonceLength, ch.rootKeyID.count == KeyID.length,
              ch.adminKeyID.count == KeyID.length
        else {
            throw IdentityError.badChallenge
        }
    }

    /// Applies the token rules to a request.
    static func checkRequest(_ q: TMJoinRequest) throws {
        var ok = RosterFields.isScope(q.scope) && RosterFields.isNodeID(q.nodeID)
            && q.deviceNonce.count == nonceLength
            && (try? IdentityPublicKey(sec1: q.identityPublicKey)) != nil
        switch q.kind {
        case .node, .app:
            ok = ok && RosterFields.isMailbox(q.mailbox) && RosterFields.isNATSUser(q.natsUser)
        default:
            ok = false
        }
        guard ok else {
            throw IdentityError.badRequest
        }
    }

    private static func hash(context: String, message: Data) -> Data {
        var h = SHA256()
        h.update(data: Data(context.utf8))
        h.update(data: Data([0]))
        h.update(data: message)
        return Data(h.finalize())
    }
}
