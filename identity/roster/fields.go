package roster

import (
	"regexp"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// Token rules of contracts 1.1.
var (
	scopeRe   = regexp.MustCompile(`^[a-z0-9][a-z0-9-]{0,31}$`)
	nodeIDRe  = regexp.MustCompile(`^[a-z0-9][a-z0-9-]{0,31}$`)
	roleRe    = regexp.MustCompile(`^[a-z0-9][a-z0-9-]{0,31}$`)
	mailboxRe = regexp.MustCompile(`^[a-z0-9]{12,40}$`)
	natsRe    = regexp.MustCompile(`^U[A-Z2-7]{55}$`)
)

// ValidScope reports whether s is a scope id; "local" is reserved.
func ValidScope(s string) bool { return scopeRe.MatchString(s) && s != "local" }

// ValidNodeID reports whether s is a node id.
func ValidNodeID(s string) bool { return nodeIDRe.MatchString(s) }

// ValidRole reports whether s is a role token.
func ValidRole(s string) bool { return roleRe.MatchString(s) }

// ValidMailbox reports whether s is a mailbox id.
func ValidMailbox(s string) bool { return mailboxRe.MatchString(s) }

// ValidNATSUser reports whether s has the shape of a NATS user public nkey.
// The checksum is the server's to check; the shape is the same in all three
// languages.
func ValidNATSUser(s string) bool { return natsRe.MatchString(s) }

// signingKey parses a SEC1 key and checks it against its claimed key id.
func signingKey(pub, keyID []byte) (idkey.PublicKey, bool) {
	k, err := idkey.ParsePublicKey(pub)
	if err != nil {
		return idkey.PublicKey{}, false
	}
	id, ok := idkey.KeyIDFromBytes(keyID)
	return k, ok && id == k.KeyID()
}

// nodeFieldsOK checks a NodeRecord's own fields (rule N2).
func nodeFieldsOK(n *thalmeshv1.NodeRecord) bool {
	if !ValidNodeID(n.GetNodeId()) {
		return false
	}
	if _, ok := signingKey(n.GetIdentityPublicKey(), n.GetKeyId()); !ok {
		return false
	}
	for _, r := range n.GetRolesAllowed() {
		if !ValidRole(r) {
			return false
		}
	}
	if !peerUserOK(n) {
		return false
	}
	switch n.GetKind() {
	case thalmeshv1.DeviceKind_DEVICE_KIND_NODE, thalmeshv1.DeviceKind_DEVICE_KIND_APP:
		return ValidMailbox(n.GetMailbox()) && ValidNATSUser(n.GetNatsUser())
	case thalmeshv1.DeviceKind_DEVICE_KIND_ADMIN:
		return n.GetMailbox() == "" && (n.GetNatsUser() == "" || ValidNATSUser(n.GetNatsUser()))
	default:
		return false
	}
}

// HubRole is the role a node needs to carry a peer_nats_user (contracts
// 3.3): the one role the identity rules name, because the peer user grants
// hub-to-hub access.
const HubRole = "hub"

// peerUserOK is the N2 part for peer_nats_user: empty, or a valid user
// nkey on a node whose roles include HubRole, and not its own nats_user.
// Uniqueness across every nats_user and peer user is N4's.
func peerUserOK(n *thalmeshv1.NodeRecord) bool {
	p := n.GetPeerNatsUser()
	if p == "" {
		return true
	}
	return ValidNATSUser(p) && p != n.GetNatsUser() && slices.Contains(n.GetRolesAllowed(), HubRole)
}
