package main

import (
	"slices"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// A hub (lagging or hostile) still serves admin B's superseded NodeRecord
// for node "n" after admin C re-enrolled "n" with a new key. The pull must
// not let --keep-node re-sign B's old record over node.n and revert the
// re-enrolment to the old key.
func TestPulledStaleNodeRecordIsNotKept(t *testing.T) { pulledStale(t, false) }

// The same with the old key revoked by C, as approve --re-enrol writes it.
func TestPulledStaleNodeRecordWithOldKeyRevoked(t *testing.T) { pulledStale(t, true) }

func pulledStale(t *testing.T, withRevocation bool) {
	h, root := withHub(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	put := func(signer string, enrolled int64, user string) idkey.KeyID {
		sk, _ := idkey.LoadIdentityKey(h.path(signer))
		k, _ := idkey.GenerateKey()
		kid := k.PublicKey().KeyID()
		sr, _ := roster.Sign(sk, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
			Scope: "scope-a", NodeId: "n", Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
			IdentityPublicKey: k.PublicKey().Bytes(), KeyId: kid[:], Mailbox: "nmailboxaaaaaaaaaaaa",
			NatsUser: "U" + strings.Repeat(user, 55), RolesAllowed: []string{"assistant"}, EnrolledAtUnixMs: enrolled})
		if err := (rosterdir.Dir{Path: h.path("roster")}).Put(rosterdir.NodeKey("n"), sr); err != nil {
			t.Fatal(err)
		}
		return kid
	}
	oldKey := put("b.key", 1, "O")
	stale := shownID(t, h, "b.key", "n")
	copyDir(t, h.path("roster"), h.path("hub")) // the hub keeps B's record
	newKey := put("c.key", 2, "N")              // C re-enrols n (old key lost)
	if withRevocation {
		ck, _ := idkey.LoadIdentityKey(h.path("c.key"))
		rv, _ := roster.Sign(ck, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{Scope: "scope-a", KeyId: oldKey[:], NodeId: "n"})
		if err := (rosterdir.Dir{Path: h.path("roster")}).Put(rosterdir.RevokedKey(oldKey, ck.PublicKey().KeyID(), rv.GetRecord()), rv); err != nil {
			t.Fatal(err)
		}
	}
	if n, ok := loadDir(t, h, root).Node("n"); !ok || n.KeyID != newKey {
		t.Fatal("setup: n is not on its new key")
	}
	h.hubs = fakeHubs{"hub-a": h.path("hub")}
	args := []string{"roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", keyIDOf(t, h, "b.key"), "--resign-key", h.path("c.key"),
		"--reason", "retired"}
	if _, err := h.run("", append(args, "--keep-node", stale)...); err == nil || !strings.Contains(err.Error(), "enrolled no node") {
		t.Fatalf("--keep-node of a superseded record: %v", err)
	}
	h.must("", args...)
	if n, ok := loadDir(t, h, root).Node("n"); !ok || n.KeyID != newKey {
		t.Fatalf("node n left its key %s (superseded: %s)", newKey, oldKey)
	}
}

// The admin revoked node-b (lost), and hub-a still serves node.node-b. The
// root then revokes the admin keeping its valid node and dropping its
// revocations: node-b's key must not come back unnamed.
func TestPulledRevokedNodeIsNotRevived(t *testing.T) {
	h, root := withHub(t)
	if _, err := h.pair(root, "node-b", "y"); err != nil {
		t.Fatal(err)
	}
	addAdmin(t, h, "admin2.key")
	copyDir(t, h.path("roster"), h.path("hub"))
	if _, err := h.run("", "roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("admin.key"), "--node", "node-b", "--reason", "lost"); err != nil {
		t.Fatal(err)
	}
	copyDir(t, h.path("roster"), h.path("hub")) // the hub has the revocation and still node.node-b
	h.hubs = fakeHubs{"hub-a": h.path("hub")}
	h.must("", "roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", keyIDOf(t, h, "admin.key"), "--resign-key", h.path("admin2.key"),
		"--keep-node", shownID(t, h, "admin.key", "hub-a"), "--drop-all-revocations")
	r := loadDir(t, h, root)
	if _, ok := r.Node("node-b"); ok {
		t.Fatal("node-b's revoked key came back")
	}
	if _, ok := r.Node("hub-a"); !ok {
		t.Fatal("the kept hub-a is gone")
	}
}

// urlRecorder notes the URLs each hub is fetched over.
type urlRecorder struct {
	fakeHubs
	urls map[string][]string
}

func (u urlRecorder) fetch(hubID string, urls []string, scope string, store func([]*thalmeshv1.SignedRecord) error) error {
	u.urls[hubID] = urls
	return u.fakeHubs.fetch(hubID, urls, scope, store)
}

// hub-a holds hub-b's newer NodeRecord with a new client URL: hub-b is
// fetched over that one in the same run.
func TestPullUsesTheNewestHubURLs(t *testing.T) {
	h, root := withHub(t)
	if _, err := h.pair(root, "hub-b", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	h.must("", "roster", "set-hubs", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--hub", "hub-a", "--hub", "hub-b")
	copyDir(t, h.path("roster"), h.path("a"))
	b, _ := loadDir(t, h, root).Node("hub-b")
	moved := proto.Clone(b.Record).(*thalmeshv1.NodeRecord)
	moved.AppWebsocketUrls = []string{"wss://moved.example:443"}
	moved.EnrolledAtUnixMs++
	k, _ := idkey.LoadIdentityKey(h.path("admin.key"))
	sr, _ := roster.Sign(k, thalmeshv1.RecordType_RECORD_TYPE_NODE, moved)
	if err := (rosterdir.Dir{Path: h.path("a")}).Put(rosterdir.NodeKey("hub-b"), sr); err != nil {
		t.Fatal(err)
	}
	rk, _ := rootKey("scope-a", root)
	rec := urlRecorder{fakeHubs{"hub-a": h.path("a")}, map[string][]string{}}
	if err := pullHubs(env{stdout: &strings.Builder{}, now: h.harnessNow}, rec, rk, rosterdir.Dir{Path: h.path("roster")}, false); err != nil {
		t.Fatal(err)
	}
	if got := rec.urls["hub-b"]; !slices.Equal(got, moved.AppWebsocketUrls) {
		t.Fatalf("hub-b was fetched over %v", got)
	}
}
