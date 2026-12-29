import Foundation
import ThalmeshMessaging

/// Token rules of contracts 1.1 and the field checks of rules N2 and C2.
public enum RosterFields {
    private static func isLower(_ c: UInt8) -> Bool { c >= 0x61 && c <= 0x7a }
    private static func isDigit(_ c: UInt8) -> Bool { c >= 0x30 && c <= 0x39 }

    // ^[a-z0-9][a-z0-9-]{0,31}$
    private static func isToken(_ s: String) -> Bool {
        let chars = Array(s.utf8)
        guard (1...32).contains(chars.count), isLower(chars[0]) || isDigit(chars[0]) else {
            return false
        }
        return chars.dropFirst().allSatisfy { isLower($0) || isDigit($0) || $0 == 0x2d }
    }

    /// Whether `s` is a scope id; "local" is reserved.
    public static func isScope(_ s: String) -> Bool {
        isToken(s) && s != "local"
    }

    /// Whether `s` is a node id.
    public static func isNodeID(_ s: String) -> Bool {
        isToken(s)
    }

    /// Whether `s` is a role token.
    public static func isRole(_ s: String) -> Bool {
        isToken(s)
    }

    /// Whether `s` is a mailbox id: `^[a-z0-9]{12,40}$`.
    public static func isMailbox(_ s: String) -> Bool {
        let chars = Array(s.utf8)
        return (12...40).contains(chars.count) && chars.allSatisfy { isLower($0) || isDigit($0) }
    }

    /// Whether `s` has the shape of a NATS user nkey: `^U[A-Z2-7]{55}$`.
    public static func isNATSUser(_ s: String) -> Bool {
        let chars = Array(s.utf8)
        return chars.count == 56 && chars[0] == 0x55
            && chars.dropFirst().allSatisfy { ($0 >= 0x41 && $0 <= 0x5a) || ($0 >= 0x32 && $0 <= 0x37) }
    }

    /// Parses a SEC1 key and checks it against its claimed key id.
    static func signingKey(_ pub: Data, keyID: Data) -> IdentityPublicKey? {
        guard let key = try? IdentityPublicKey(sec1: pub), let id = KeyID(bytes: keyID), id == key.keyID else {
            return nil
        }
        return key
    }

    /// The role a node needs to carry a peer_nats_user (contracts 3.3).
    static let hubRole = "hub"

    /// The N2 part for peer_nats_user: empty, or a NATS user nkey on a node
    /// whose roles include `hubRole` and not its own nats_user. Uniqueness
    /// across every NATS user is N4's.
    static func peerUserOK(_ n: TMNodeRecord) -> Bool {
        let peer = n.peerNatsUser
        return peer.isEmpty || (isNATSUser(peer) && peer != n.natsUser && n.rolesAllowed.contains(hubRole))
    }

    /// Rule C2: a SchedulerClaim's own fields.
    static func claimFieldsOK(_ c: TMSchedulerClaim) -> Bool {
        isNodeID(c.hostNodeID) && (c.schedulerRole.isEmpty || isRole(c.schedulerRole)) && c.epoch > 0
    }

    /// Rule N2: a NodeRecord's own fields.
    static func nodeFieldsOK(_ n: TMNodeRecord) -> Bool {
        guard isNodeID(n.nodeID), signingKey(n.identityPublicKey, keyID: n.keyID) != nil,
              n.rolesAllowed.allSatisfy(isRole), peerUserOK(n)
        else {
            return false
        }
        switch n.kind {
        case .node, .app:
            return isMailbox(n.mailbox) && isNATSUser(n.natsUser)
        case .admin:
            return n.mailbox.isEmpty && (n.natsUser.isEmpty || isNATSUser(n.natsUser))
        default:
            return false
        }
    }
}
