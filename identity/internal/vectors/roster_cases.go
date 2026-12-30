package vectors

import (
	"bytes"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// everyRule adds to the healthy scope one record per rule it must break.
func everyRule() *recs {
	root, admin, nodeA, stranger := Key("root"), Key("admin-1"), Key("node-a"), Key("stranger")
	r := base()
	otherScope := node("node-x", Now)
	otherScope.Scope = "scope-b"
	r.bad("R1", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, otherScope))
	unknown := sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-x", Now))
	unknown.Type = 99
	r.bad("R1", unknown)
	r.bad("S1", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
		Scope: Scope, RootPublicKey: root.PublicKey().Bytes(), Version: 7}))
	r.bad("S2", sign(root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
		Scope: Scope, RootPublicKey: admin.PublicKey().Bytes(), Version: 8}))
	r.bad("S3", sign(root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
		Scope: Scope, RootPublicKey: root.PublicKey().Bytes(), Hubs: []string{"Bad Hub"}, Version: 9}))
	r.bad("A1", adminRecord(admin, stranger))
	badAdmin := &thalmeshv1.AdminRecord{Scope: Scope, AdminPublicKey: stranger.PublicKey().Bytes(), KeyId: keyID(admin)}
	r.bad("A2", sign(root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, badAdmin))
	r.bad("V1", revocation(nodeA, Key("node-b"), "node-b"))
	r.bad("N1", sign(nodeA, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-x", Now)))
	badMailbox := node("node-x", Now)
	badMailbox.Mailbox = "Not-A-Mailbox"
	r.bad("N2", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, badMailbox))
	shared := node("node-y", Now)
	shared.Mailbox = node("app-c", 0).GetMailbox()
	r.bad("N4", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, shared))
	r.bad("E1", resignEpochWith(nodeA, epochRecord("node-b", EpochKey("node-a-3", Now)), func(*thalmeshv1.EpochKeyRecord) {}))
	badID := epochRecord("node-b", EpochKey("node-b-2", Now))
	r.bad("E2", resignEpoch(badID, "node-b", func(e *thalmeshv1.EpochKeyRecord) { e.EpochKeyId[0] ^= 1 }))
	r.bad("E3", epochRecord("node-b", EpochKey("node-b-3", Now+2*60_000+1)))
	rootID := keyID(root)
	r.bad("V3", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{Scope: Scope, KeyId: rootID}))
	malformedMailbox := &thalmeshv1.RevocationRecord{Scope: Scope, KeyId: keyID(Key("node-b")), NodeId: "node-b",
		Mailbox: "Not-A-Mailbox"}
	r.bad("V4", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, malformedMailbox))
	malformedNode := &thalmeshv1.RevocationRecord{Scope: Scope, KeyId: keyID(Key("node-b")), NodeId: "Not A Node"}
	r.bad("V4", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, malformedNode))
	wildcard := &thalmeshv1.RevocationRecord{Scope: Scope, KeyId: keyID(Key("node-b")), NatsUser: "*"}
	r.bad("V4", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, wildcard))
	r.bad("N1", sign(root, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-r", Now)))
	swapped := sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-s", Now))
	swapped.Type = thalmeshv1.RecordType_RECORD_TYPE_REVOCATION // a valid type, not the one signed
	r.bad("V1", swapped)
	r.bad("A2", adminRecord(root, root))
	r.bad("E3", epochRecord("node-b", EpochKey("node-b-4", 0)))
	r.bad("R1", signRaw(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, invalidUTF8(marshal(node("node-u", Now)), "node-u")))
	// The shared mailbox also takes app-c out (both claims are rejected).
	r.intend[4] = "N4"
	r.leases = append(r.leases,
		sign(nodeA, thalmeshv1.RecordType_RECORD_TYPE_LEASE, &thalmeshv1.LeaseRecord{Scope: Scope, Role: "hub", HolderNode: "node-a", Epoch: 4}),
		sign(nodeA, thalmeshv1.RecordType_RECORD_TYPE_LEASE, &thalmeshv1.LeaseRecord{Scope: Scope, Role: "relay", HolderNode: "node-a", Epoch: 4}),
		sign(Key("app-c"), thalmeshv1.RecordType_RECORD_TYPE_LEASE, &thalmeshv1.LeaseRecord{Scope: Scope, Role: "hub", HolderNode: "node-a", Epoch: 5}),
		sign(nodeA, thalmeshv1.RecordType_RECORD_TYPE_LEASE, &thalmeshv1.LeaseRecord{Scope: "scope-b", Role: "hub", HolderNode: "node-a", Epoch: 6}),
	)
	return r
}

// resignEpoch edits an epoch record's content and signs it again with the
// node's own key, so only the edited field is wrong.
func resignEpoch(sr *thalmeshv1.SignedRecord, nodeID string, edit func(*thalmeshv1.EpochKeyRecord)) *thalmeshv1.SignedRecord {
	return resignEpochWith(Key(nodeID), sr, edit)
}

// resignEpochWith edits an epoch record and signs it with s.
func resignEpochWith(s idkey.Signer, sr *thalmeshv1.SignedRecord, edit func(*thalmeshv1.EpochKeyRecord)) *thalmeshv1.SignedRecord {
	var e thalmeshv1.EpochKeyRecord
	if err := proto.Unmarshal(sr.GetRecord(), &e); err != nil {
		panic(err)
	}
	edit(&e)
	return sign(s, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, &e)
}

// revokedNode revokes node-b: its node record (N3) and epoch key (E1) go,
// and its key stays out when re-enrolled under another node id (N3).
func revokedNode() *recs {
	admin := Key("admin-1")
	r := base()
	r.intend = map[int]string{3: "N3", 7: "E1"}
	r.add(revocation(admin, Key("node-b"), "node-b"))
	again := node("node-b", Now)
	again.NodeId = "node-z"
	again.Mailbox = "mbox" + "zzzzzzzzzzzzzzzz"
	again.NatsUser = "U" + "ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ"
	r.bad("N3", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, again))
	return r
}

// revokedAdmin revokes admin-1 by the root: everything it signed goes, and
// admin-2 re-signs node-a.
func revokedAdmin() *recs {
	root, admin2 := Key("root"), Key("admin-2")
	r := base()
	r.intend = map[int]string{1: "A3", 2: "N1", 3: "N1", 4: "N1", 7: "E1"} // node-a, re-signed, keeps its epoch keys
	r.add(revocation(root, Key("admin-1"), ""))
	r.add(adminRecord(root, admin2))
	r.add(sign(admin2, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-a", Now-100, "hub")))
	r.add(epochRecord("node-a", EpochKey("node-a-4", Now-50)))
	return r
}

// scopeVersions: version 2 supersedes 1; two different version 3 records
// conflict, so version 2 stays.
func scopeVersions() *recs {
	r := base()
	r.intend = map[int]string{0: "S4"}
	r.add(scopeRecord(2, "node-a", "node-b"))
	r.bad("S4", scopeRecord(3, "node-a"))
	r.bad("S4", scopeRecord(3, "node-b"))
	return r
}

// reEnrolment: node-b is revoked and enrolled again with a new key; the
// later record wins and the old one is out.
func reEnrolment() *recs {
	admin := Key("admin-1")
	r := base()
	r.intend = map[int]string{3: "N3", 7: "E1"}
	r.add(revocation(admin, Key("node-b"), "node-b"))
	fresh := node("node-b", Now-10)
	k := Key("node-b-new")
	fresh.IdentityPublicKey = k.PublicKey().Bytes()
	fresh.KeyId = keyID(k)
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, fresh))
	return r
}

// adminRevokesAdmin: admin-2 revokes admin-1. admin-1 is out (A3), its node
// records and its revocation of node-b no longer count.
func adminRevokesAdmin() *recs {
	root, admin1, admin2 := Key("root"), Key("admin-1"), Key("admin-2")
	r := base()
	r.intend = map[int]string{1: "A3", 2: "N1", 3: "N1", 4: "N1", 5: "E1", 6: "E1", 7: "E1"}
	r.add(adminRecord(root, admin2))
	r.bad("V1", revocation(admin1, Key("node-b"), "node-b"))
	r.add(revocation(admin2, admin1, ""))
	return r
}

// adminsRevokeEachOther: both admins are out, so no node record is valid.
func adminsRevokeEachOther() *recs {
	root, admin1, admin2 := Key("root"), Key("admin-1"), Key("admin-2")
	r := base()
	r.intend = map[int]string{1: "A3", 2: "N1", 3: "N1", 4: "N1"}
	r.add(adminRecord(root, admin2))
	r.add(revocation(admin2, admin1, ""))
	r.add(revocation(admin1, admin2, ""))
	return r
}

// adminsRevokeEachOtherReversed: the same records in the other order; the
// verdict does not depend on order.
func adminsRevokeEachOtherReversed() *recs {
	root, admin1, admin2 := Key("root"), Key("admin-1"), Key("admin-2")
	r := base()
	r.intend = map[int]string{1: "A3", 2: "N1", 3: "N1", 4: "N1", 8: "A3"}
	r.add(adminRecord(root, admin2))
	r.add(revocation(admin1, admin2, ""))
	r.add(revocation(admin2, admin1, ""))
	return r
}

// enrolmentTie: two different records enrol node-t at the same time; both
// are out (N4).
func enrolmentTie() *recs {
	admin := Key("admin-1")
	r := base()
	t1 := node("node-t", Now-5)
	t2 := node("node-t", Now-5)
	t2.RolesAllowed = []string{"assistant"}
	r.bad("N4", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, t1))
	r.bad("N4", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, t2))
	return r
}

// invalidUTF8 replaces the string field value old in raw by bytes of the
// same length that are not UTF-8, so every parser must refuse the message.
func invalidUTF8(raw []byte, old string) []byte {
	i := bytes.Index(raw, []byte(old))
	if i < 0 {
		panic("vectors: string not found")
	}
	out := append([]byte(nil), raw...)
	out[i+len(old)-2], out[i+len(old)-1] = 0xff, 0xfe
	return out
}

// signRaw signs record bytes that the Go encoder would not produce.
func signRaw(s idkey.Signer, t thalmeshv1.RecordType, raw []byte) *thalmeshv1.SignedRecord {
	sig, err := idkey.SignNormalized(s, roster.RecordContext, roster.SignatureInput(t, raw))
	if err != nil {
		panic(err)
	}
	return &thalmeshv1.SignedRecord{Type: t, Record: raw, Signature: &thalmeshv1.Signature{
		Algorithm: thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256,
		KeyId:     keyID(s.(*idkey.PrivateKey)), Value: sig}}
}

// severalRevocations: node-b's key is revoked three times; the roster shows
// the root-signed one, and of two admin-signed ones the one with more fields.
func severalRevocations() *recs {
	root, admin := Key("root"), Key("admin-1")
	r := base()
	r.intend = map[int]string{3: "N3", 7: "E1"}
	nodeB := node("node-b", 0)
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(Key("node-b")), NodeId: "node-b"}))
	r.add(sign(root, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(Key("node-b")), NodeId: "node-b", Mailbox: nodeB.GetMailbox()}))
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(Key("node-b")), NodeId: "node-b", Mailbox: nodeB.GetMailbox(), NatsUser: nodeB.GetNatsUser()}))
	// app-c: two admin-signed ones; the one with more fields set is shown.
	app := node("app-c", 0)
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(Key("app-c")), NodeId: "app-c"}))
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(Key("app-c")), NodeId: "app-c", NatsUser: app.GetNatsUser()}))
	r.intend[4] = "N3"
	return r
}

// malformedKeyID: an admin-signed node record whose key_id is not 16 bytes
// is rejected (N2), and next to it a revocation of the all-zero key id with
// a NATS user of its own is valid.
func malformedKeyID() *recs {
	admin := Key("admin-1")
	r := base()
	bad := node("node-m", Now)
	bad.KeyId = bad.KeyId[:15]
	r.bad("N2", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, bad))
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: make([]byte, 16), NatsUser: "U" + strings.Repeat("Z", 55)}))
	return r
}

// rootRevokesTheRevoker: admin-2 revokes admin-1, then the root revokes
// admin-2. admin-2's revocation stops counting (its signer is root-revoked),
// so admin-1 is valid again: the recovery path (contracts 1.4).
func rootRevokesTheRevoker() *recs {
	root, admin1, admin2 := Key("root"), Key("admin-1"), Key("admin-2")
	r := base()
	r.add(adminRecord(root, admin2))
	r.bad("V1", revocation(admin2, admin1, ""))
	r.add(revocation(root, admin2, ""))
	r.intend[8] = "A3"
	return r
}

// revocationChain: admin-1 revokes admin-2 and admin-2 revokes admin-3.
// Neither signer is root-revoked, so both admin revocations count: admin-2
// and admin-3 are out, admin-1 stays.
func revocationChain() *recs {
	root, admin1, admin2, admin3 := Key("root"), Key("admin-1"), Key("admin-2"), Key("admin-3")
	r := base()
	r.add(adminRecord(root, admin2))
	r.add(adminRecord(root, admin3))
	r.add(revocation(admin1, admin2, ""))
	r.add(revocation(admin2, admin3, ""))
	r.intend = map[int]string{8: "A3", 9: "A3"}
	return r
}

// nodeRevocationByRootRevokedAdmin: admin-2 revokes node-b, the root revokes
// admin-2: the node revocation does not count, node-b stays valid.
func nodeRevocationByRootRevokedAdmin() *recs {
	root, admin2 := Key("root"), Key("admin-2")
	r := base()
	r.add(adminRecord(root, admin2))
	r.bad("V1", revocation(admin2, Key("node-b"), "node-b"))
	r.add(revocation(root, admin2, ""))
	r.intend[8] = "A3"
	return r
}

// peerUsers: a hub with a valid peer user is valid; a peer user on a node
// without the hub role, one equal to the node's own nats_user, one that is
// not an nkey (N2), and one equal to another node's nats_user (N4, both out).
func peerUsers() *recs {
	admin := Key("admin-1")
	r := base()
	withPeer := func(id string, at int64, peer string, roles ...string) *thalmeshv1.SignedRecord {
		n := node(id, at, roles...)
		n.PeerNatsUser = peer
		return sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, n)
	}
	r.list[2] = withPeer("node-a", Now-900, "U"+strings.Repeat("P", 55), "hub", "assistant")
	r.bad("N2", withPeer("node-d", Now, "U"+strings.Repeat("Q", 55)))
	r.bad("N2", withPeer("node-e", Now, node("node-e", 0).GetNatsUser(), "hub"))
	r.bad("N2", withPeer("node-f", Now, "not-an-nkey", "hub"))
	r.bad("N4", withPeer("node-g", Now, node("node-b", 0).GetNatsUser(), "hub"))
	r.intend[3] = "N4" // node-b shares its NATS user with node-g's peer user
	return r
}

// adminRecords: an admin record whose nats_user is not an nkey (A2); two
// records for admin-2 (the one with more fields is kept, the other A2); two
// admins sharing a NATS user (admin-3 and admin-4, both A2); and a node
// claiming admin-2's NATS user (N4, the admin stays).
func adminRecords() *recs {
	root := Key("root")
	r := base()
	adminUser := "U" + strings.Repeat("M", 55)
	shared := "U" + strings.Repeat("S", 55)
	withUser := func(k string, user, label string) *thalmeshv1.SignedRecord {
		a := &thalmeshv1.AdminRecord{Scope: Scope, AdminPublicKey: Key(k).PublicKey().Bytes(), KeyId: keyID(Key(k)), Label: label, NatsUser: user}
		return sign(root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, a)
	}
	r.bad("A2", withUser("admin-5", "not-an-nkey", "approver"))
	r.add(withUser("admin-2", adminUser, "approver"))
	r.bad("A2", withUser("admin-2", "", "approver"))
	r.bad("A2", withUser("admin-3", shared, "approver"))
	r.bad("A2", withUser("admin-4", shared, "approver"))
	claim := node("node-m", Now)
	claim.NatsUser = adminUser
	r.bad("N4", sign(Key("admin-1"), thalmeshv1.RecordType_RECORD_TYPE_NODE, claim))
	return r
}

// adminChoice: admin-2 has two records with different issued_at (the later
// is kept, A2 for the other), admin-3 two records with equal issued_at and
// fields (the smaller bytes are kept); admin-4 reuses the NATS user of the
// root-revoked admin-5 and stays valid; a hub's peer user equal to admin-2's
// NATS user takes the hub out (N4).
func adminChoice() *recs {
	root, admin := Key("root"), Key("admin-1")
	r := base()
	rec := func(k, user, label string, at int64) *thalmeshv1.SignedRecord {
		return sign(root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
			Scope: Scope, AdminPublicKey: Key(k).PublicKey().Bytes(), KeyId: keyID(Key(k)), Label: label,
			NatsUser: user, IssuedAtUnixMs: at})
	}
	userA, userB, reused := "U"+strings.Repeat("W", 55), "U"+strings.Repeat("X", 55), "U"+strings.Repeat("Y", 55)
	r.bad("A2", rec("admin-2", userA, "approver", Now-2000))
	r.add(rec("admin-2", userB, "approver", Now-1000))
	x, y := rec("admin-3", "", "approver-x", Now-1000), rec("admin-3", "", "approver-y", Now-1000)
	if bytes.Compare(x.GetRecord(), y.GetRecord()) > 0 {
		x, y = y, x
	}
	r.add(x)
	r.bad("A2", y)
	r.add(rec("admin-5", reused, "approver", Now-3000))
	r.add(revocation(root, Key("admin-5"), ""))
	r.add(rec("admin-4", reused, "approver", Now-500))
	hub := node("node-h", Now, "hub")
	hub.PeerNatsUser = userB
	r.bad("N4", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, hub))
	r.intend[len(r.list)-4] = "A3" // admin-5, root-revoked
	return r
}

// adminMailbox: a node whose mailbox is an admin's key id in hex is rejected
// (N4): it could otherwise read that admin's _INBOX_.
func adminMailbox() *recs {
	r := base()
	n := node("node-i", Now)
	n.Mailbox = keyIDHex("admin-1")
	r.bad("N4", sign(Key("admin-1"), thalmeshv1.RecordType_RECORD_TYPE_NODE, n))
	return r
}

func keyIDHex(name string) string { return Key(name).PublicKey().KeyID().String() }

// rootRevocationMustCount: a root revocation of admin-5 that fails V4 (a
// NATS user that is not an nkey) does not count, so admin-5 still holds its
// NATS user and admin-4 reusing it is refused with it (both A2).
func rootRevocationMustCount() *recs {
	root := Key("root")
	r := base()
	shared := "U" + strings.Repeat("Y", 55)
	rec := func(k string) *thalmeshv1.SignedRecord {
		return sign(root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
			Scope: Scope, AdminPublicKey: Key(k).PublicKey().Bytes(), KeyId: keyID(Key(k)), NatsUser: shared})
	}
	r.bad("A2", rec("admin-5"))
	r.bad("V4", sign(root, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(Key("admin-5")), NatsUser: "not-an-nkey"}))
	r.bad("A2", rec("admin-4"))
	return r
}
