package main

import (
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// signNode is a NodeRecord of node with a fresh key, signed by the admin key
// file; u, a letter, makes its mailbox and NATS user.
func signNode(t *testing.T, h *harness, signerFile, node string, enrolled int64, u string) (*thalmeshv1.SignedRecord, *idkey.PrivateKey) {
	t.Helper()
	signer, err := idkey.LoadIdentityKey(h.path(signerFile))
	if err != nil {
		t.Fatal(err)
	}
	k, _ := idkey.GenerateKey()
	kid := k.PublicKey().KeyID()
	sr, err := roster.Sign(signer, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
		Scope: "scope-a", NodeId: node, Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: k.PublicKey().Bytes(), KeyId: kid[:], Mailbox: "m" + strings.Repeat(strings.ToLower(u), 19),
		NatsUser: "U" + strings.Repeat(strings.ToUpper(u), 55), RolesAllowed: []string{"assistant"}, EnrolledAtUnixMs: enrolled})
	if err != nil {
		t.Fatal(err)
	}
	return sr, k
}

func putRecord(t *testing.T, h *harness, key string, sr *thalmeshv1.SignedRecord) {
	t.Helper()
	if err := (rosterdir.Dir{Path: h.path("roster")}).Put(key, sr); err != nil {
		t.Fatal(err)
	}
}

// putRevocation stores signerFile's revocation of node's key id and returns it.
func putRevocation(t *testing.T, h *harness, signerFile string, id idkey.KeyID, node string) *thalmeshv1.SignedRecord {
	t.Helper()
	k, err := idkey.LoadIdentityKey(h.path(signerFile))
	if err != nil {
		t.Fatal(err)
	}
	sr, _ := roster.Sign(k, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{Scope: "scope-a", KeyId: id[:], NodeId: node})
	putRecord(t, h, rosterdir.RevokedKey(id, k.PublicKey().KeyID(), sr.GetRecord()), sr)
	return sr
}

// plannerFor is a planner of the root revoking the admin of targetFile.
func plannerFor(t *testing.T, h *harness, root, targetFile string) *planner {
	t.Helper()
	rk, _ := rootKey("scope-a", root)
	r, _, snap, err := rosterdir.Dir{Path: h.path("roster")}.Load(rk, h.now.UnixMilli())
	if err != nil {
		t.Fatal(err)
	}
	signer, _ := idkey.LoadIdentityKey(h.path("root.key"))
	return &planner{root: rk, r: r, snap: snap, id: idOf(t, h, targetFile), signer: signer, byRoot: true, now: h.now.UnixMilli()}
}

func (p *planner) revocationOf(t *testing.T, id idkey.KeyID) write {
	t.Helper()
	sr, err := revocation(revokeFlags{scope: "scope-a", reason: "retired"}, p.signer, &thalmeshv1.RevocationRecord{KeyId: id[:]}, p.now)
	if err != nil {
		t.Fatal(err)
	}
	return write{rosterdir.RevokedKey(id, p.signer.PublicKey().KeyID(), sr.GetRecord()), sr}
}

// B signed n's valid record (enrolled 1). Z's newer record of n (enrolled 2)
// has a revoked key, so B's is the one that counts: revoking B asks about n.
func TestValidNodeBehindAnInvalidNewerRecordNeedsADecision(t *testing.T) {
	h, root := setup(t)
	for _, k := range []string{"b.key", "z.key", "c.key"} {
		addAdmin(t, h, k)
	}
	current, _ := signNode(t, h, "b.key", "n", 1, "b")
	newer, newerKey := signNode(t, h, "z.key", "n", 2, "z")
	putRecord(t, h, rosterdir.NodeKey("n"), current)
	putRecord(t, h, "conflict.newer", newer)
	putRevocation(t, h, "root.key", newerKey.PublicKey().KeyID(), "n")
	b := keyIDOf(t, h, "b.key")
	_, err := revokeAs(h, root, "root.key", b, "--resign-key", h.path("c.key"))
	if err == nil || !strings.Contains(err.Error(), "enrolled these nodes") {
		t.Fatalf("no decision asked about n: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", b, "--resign-key", h.path("c.key"),
		"--keep-node", shownID(t, h, "b.key", "n")); err != nil {
		t.Fatal(err)
	}
	if _, ok := loadDir(t, h, root).Node("n"); !ok {
		t.Fatal("the kept node is not valid")
	}
}

// The admin revoked node-b's key and its NodeRecord is still around (a hub
// serves it): dropping that revocation does not bring the key back.
func TestADroppedRevocationDoesNotReviveTheAdminsNode(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "c.key")
	nr, k := signNode(t, h, "admin.key", "node-b", 1, "b")
	putRecord(t, h, rosterdir.NodeKey("node-b"), nr)
	putRevocation(t, h, "admin.key", k.PublicKey().KeyID(), "node-b")
	if _, err := revokeAs(h, root, "root.key", keyIDOf(t, h, "admin.key"), "--resign-key", h.path("c.key"),
		"--drop-all-revocations"); err != nil {
		t.Fatal(err)
	}
	if _, ok := loadDir(t, h, root).Node("node-b"); ok {
		t.Fatal("node-b's revoked key came back")
	}
}

// check refuses to revive a kept node that was not valid, unless named.
func TestCheckRefusesReviveOfAKeptNode(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "c.key")
	nr, k := signNode(t, h, "admin.key", "node-b", 1, "b")
	putRecord(t, h, rosterdir.NodeKey("node-b"), nr)
	putRevocation(t, h, "admin.key", k.PublicKey().KeyID(), "node-b")
	p := plannerFor(t, h, root, "admin.key")
	p.keptNodes = []string{"node-b"}
	c, _ := idkey.LoadIdentityKey(h.path("c.key"))
	var n thalmeshv1.NodeRecord
	if err := proto.Unmarshal(nr.GetRecord(), &n); err != nil {
		t.Fatal(err)
	}
	resigned, err := roster.Sign(c, thalmeshv1.RecordType_RECORD_TYPE_NODE, &n)
	if err != nil {
		t.Fatal(err)
	}
	plan := []write{{rosterdir.NodeKey("node-b"), resigned}, p.revocationOf(t, p.id)}
	if err := p.check(plan); err == nil || !strings.Contains(err.Error(), "make valid again: node node-b") {
		t.Fatalf("a kept, revoked node is revived without --allow-revive: %v", err)
	}
	p.f.allowRevive = multi{"node-b"}
	if err := p.check(plan); err != nil {
		t.Fatalf("a named revival is refused: %v", err)
	}
}

// Keeping n while dropping the revocation of its newer key would move n to
// that key: refused, and nothing is written.
func TestKeptNodeMayNotMoveToAnotherKey(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "z.key")
	current, key := signNode(t, h, "b.key", "n", 1, "b")
	newer, newerKey := signNode(t, h, "z.key", "n", 2, "z")
	putRecord(t, h, rosterdir.NodeKey("n"), current)
	putRecord(t, h, "conflict.newer", newer)
	putRevocation(t, h, "b.key", newerKey.PublicKey().KeyID(), "n")
	_, err := revokeAs(h, root, "root.key", keyIDOf(t, h, "b.key"), "--resign-key", h.path("z.key"),
		"--keep-node", shownID(t, h, "b.key", "n"), "--drop-all-revocations")
	if err == nil || !strings.Contains(err.Error(), "would move the node from key") {
		t.Fatalf("n moved to another key: %v", err)
	}
	r := loadDir(t, h, root)
	if n, ok := r.Node("n"); !ok || n.KeyID != key.PublicKey().KeyID() || !r.IsAdmin(idOf(t, h, "b.key")) {
		t.Fatal("a refused run wrote something")
	}
}

// check refuses a plan that loses a node nobody dropped or another admin.
func TestCheckRefusesUndecidedLosses(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	nr, _ := signNode(t, h, "b.key", "n", 1, "b")
	putRecord(t, h, rosterdir.NodeKey("n"), nr)
	p := plannerFor(t, h, root, "b.key")
	own := p.revocationOf(t, p.id)
	if err := p.check([]write{own}); err == nil || !strings.Contains(err.Error(), "take out node n") {
		t.Fatalf("n lost without a decision: %v", err)
	}
	p.droppedNodes = []string{"n"}
	if err := p.check([]write{own}); err != nil {
		t.Fatalf("a dropped node is refused: %v", err)
	}
	c := idOf(t, h, "c.key")
	if err := p.check([]write{p.revocationOf(t, c), own}); err == nil || !strings.Contains(err.Error(), "take out admin "+c.String()) {
		t.Fatalf("admin c lost without a decision: %v", err)
	}
}
