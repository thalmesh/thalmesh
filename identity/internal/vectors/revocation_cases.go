package vectors

import (
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// Only a revocation's own content (V2-V4) and its signer (V1) decide whether
// it counts.

// fullRevocation revokes the key of node id and names the node, its NATS
// user and its mailbox, as thalmesh-id writes it.
func fullRevocation(signer idkey.Signer, id string) *thalmeshv1.SignedRecord {
	n := node(id, 0)
	return sign(signer, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: n.GetKeyId(), NodeId: id, NatsUser: n.GetNatsUser(), Mailbox: n.GetMailbox(),
		Reason: thalmeshv1.RevocationReason_REVOCATION_REASON_LOST, RevokedAtUnixMs: Now - 500})
}

// otherwiseEnrolled is a node record of node-d's key with a mailbox and a
// NATS user that no other record names.
func otherwiseEnrolled(signer idkey.Signer) *thalmeshv1.SignedRecord {
	n := node("node-d", Now-10)
	n.Mailbox, n.NatsUser = "mbox"+strings.Repeat("w", 16), "U"+strings.Repeat("W", 55)
	return sign(signer, thalmeshv1.RecordType_RECORD_TYPE_NODE, n)
}

// revokedWithoutNodeRecord: the key of node-d is revoked and no node record
// carries it.
func revokedWithoutNodeRecord() *recs {
	r := base()
	r.add(fullRevocation(Key("admin-1"), "node-d"))
	return r
}

// revokedThenEnrolledOtherwise: a revocation of node-d's key by signer, and
// another admin's node record of that key with other values: N3.
func revokedThenEnrolledOtherwise(signer string) *recs {
	r := base()
	r.add(adminRecord(Key("root"), Key("admin-2")))
	r.add(fullRevocation(Key(signer), "node-d"))
	r.bad("N3", otherwiseEnrolled(Key("admin-2")))
	return r
}

// revokedThenEnrolledByARevokedAdmin: the same with that other admin
// revoked by the root: its node record fails N1, and the key is revoked.
func revokedThenEnrolledByARevokedAdmin() *recs {
	r := base()
	r.add(adminRecord(Key("root"), Key("admin-2")))
	r.add(fullRevocation(Key("admin-1"), "node-d"))
	r.bad("N1", otherwiseEnrolled(Key("admin-2")))
	r.add(revocation(Key("root"), Key("admin-2"), ""))
	r.intend[8] = "A3"
	return r
}

// revokedAdminSignsForItsKey: a root revocation of admin-2 (A3) next to a
// node record of the same key (N1).
func revokedAdminSignsForItsKey() *recs {
	root, admin2 := Key("root"), Key("admin-2")
	user := "U" + strings.Repeat("V", 55)
	r := base()
	r.bad("A3", sign(root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
		Scope: Scope, AdminPublicKey: admin2.PublicKey().Bytes(), KeyId: keyID(admin2), Label: "approver", NatsUser: user}))
	r.add(sign(root, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(admin2), NatsUser: user,
		Reason: thalmeshv1.RevocationReason_REVOCATION_REASON_COMPROMISED, RevokedAtUnixMs: Now - 500}))
	n := node("node-e", Now-10)
	n.IdentityPublicKey, n.KeyId = admin2.PublicKey().Bytes(), keyID(admin2)
	r.bad("N1", sign(admin2, thalmeshv1.RecordType_RECORD_TYPE_NODE, n))
	return r
}

// revocationNamesAnotherNode: a revocation of node-b's key names node-a, its
// NATS user and its mailbox. node-b is out (N3, E1), and node-a stays.
func revocationNamesAnotherNode() *recs {
	a := node("node-a", 0)
	r := base()
	r.intend = map[int]string{3: "N3", 7: "E1"}
	r.add(sign(Key("admin-1"), thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(Key("node-b")), NodeId: "node-a", NatsUser: a.GetNatsUser(), Mailbox: a.GetMailbox(),
		Reason: thalmeshv1.RevocationReason_REVOCATION_REASON_LOST, RevokedAtUnixMs: Now - 500}))
	return r
}
