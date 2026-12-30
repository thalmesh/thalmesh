package main

import (
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/encoding/protowire"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// The admin being revoked goes on signing. "Keep this one, drop the rest"
// ends the matter whatever it adds.
func TestDropAllDropsWhatIsNotKept(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	for i, n := range []string{"good", "bad", "added"} {
		sr, _ := signNode(t, h, "b.key", n, 1, string(rune('g'+i)))
		putRecord(t, h, rosterdir.NodeKey(n), sr)
	}
	if _, err := revokeAs(h, root, "root.key", keyIDOf(t, h, "b.key"), "--resign-key", h.path("c.key"),
		"--keep-node", shownID(t, h, "b.key", "good"), "--drop-all-nodes"); err != nil {
		t.Fatal(err)
	}
	r := loadDir(t, h, root)
	for n, want := range map[string]bool{"good": true, "bad": false, "added": false} {
		if _, ok := r.Node(n); ok != want {
			t.Errorf("node %s valid: %v", n, ok)
		}
	}
}

// A record with a field from a newer version is listed by its hash, but the
// tool cannot say what the field means, so no honest admin signs it.
func TestARecordWithUnknownFieldsCannotBeKept(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	plain, _ := signNode(t, h, "b.key", "n", 1, "g")
	var n thalmeshv1.NodeRecord
	if err := proto.Unmarshal(plain.GetRecord(), &n); err != nil {
		t.Fatal(err)
	}
	n.ProtoReflect().SetUnknown(protowire.AppendString(protowire.AppendTag(nil, 1000, protowire.BytesType), "grant"))
	b, _ := idkey.LoadIdentityKey(h.path("b.key"))
	sr, err := roster.Sign(b, thalmeshv1.RecordType_RECORD_TYPE_NODE, &n)
	if err != nil {
		t.Fatal(err)
	}
	putRecord(t, h, rosterdir.NodeKey("n"), sr)
	id := shownID(t, h, "b.key", "n")
	_, err = revokeAs(h, root, "root.key", keyIDOf(t, h, "b.key"), "--resign-key", h.path("c.key"), "--keep-node", id)
	if err == nil || !strings.Contains(err.Error(), "fields that this version of thalmesh-id does not know") {
		t.Fatalf("a record with an unknown field was kept: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", keyIDOf(t, h, "b.key"), "--drop-node", id); err != nil {
		t.Fatal(err)
	}
}

// b "revokes" node n's key with another node's mailbox. That never counted
// (V4), and kept it would not count either: the operator must not believe
// that n is out.
func TestAKeptRevocationMustCount(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	nr, k := signNode(t, h, "c.key", "n", 1, "n")
	putRecord(t, h, rosterdir.NodeKey("n"), nr)
	id := putPurge(t, h, "b.key", k.PublicKey().KeyID(), "othermailboxaaaaaaaa")
	b := idOf(t, h, "b.key")
	_, err := revokeAs(h, root, "root.key", b.String(), "--resign-key", h.path("c.key"), "--keep-revocation", id)
	if err == nil || !strings.Contains(err.Error(), "this revocation would not count") {
		t.Fatalf("kept a revocation that does not count: %v", err)
	}
	r := loadDir(t, h, root)
	if _, ok := r.Node("n"); !ok || !r.IsAdmin(b) {
		t.Fatal("a refused run wrote something")
	}
}

// A run stopped before the admin's own revocation. The next one pulls the
// hub's copy of the node record, still signed by the admin, so it asks again
// and takes the same answer.
func TestRerunAfterAStopWithAHub(t *testing.T) {
	h, root := withHub(t)
	addAdmin(t, h, "c.key")
	copyDir(t, h.path("roster"), h.path("hub"))
	h.hubs = fakeHubs{"hub-a": h.path("hub")}
	id := shownID(t, h, "admin.key", "hub-a")
	p := plannerFor(t, h, root, "admin.key")
	p.e = env{stdout: &strings.Builder{}}
	p.f = revokeFlags{scope: "scope-a", reason: "retired", keepNode: multi{id}, resignKey: h.path("c.key")}
	plan, err := p.plan()
	if err != nil || len(plan) != 2 {
		t.Fatalf("%d writes, %v", len(plan), err)
	}
	putRecord(t, h, plan[0].key, plan[0].rec)
	h.must("", "roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", p.id.String(), "--resign-key", h.path("c.key"), "--keep-node", id)
	r := loadDir(t, h, root)
	if _, ok := r.Node("hub-a"); !ok || r.IsAdmin(p.id) {
		t.Fatal("hub-a is gone or the admin is still valid")
	}
}
