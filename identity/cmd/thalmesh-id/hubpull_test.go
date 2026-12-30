package main

import (
	"encoding/hex"
	"time"

	"google.golang.org/protobuf/proto"
	"slices"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// withHub makes setup's scope with hub-a enrolled (it has a client URL).
func withHub(t *testing.T) (*harness, string) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	return h, root
}

// Admin A revokes rogue admin R from its own terminal (directory "a", which
// hub-a holds); the root revokes A from a directory without that
// revocation. The pull brings it in, so the tool asks about it, and with
// --keep R stays out on what the hubs hold.
func TestRevokePullsEveryHubFirst(t *testing.T) {
	h, root := withHub(t)
	addAdmin(t, h, "rogue.key")
	addAdmin(t, h, "resigner.key")
	rid := idOf(t, h, "rogue.key")
	copyDir(t, h.path("roster"), h.path("a"))
	h.must("", "roster", "revoke", "--dir", h.path("a"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("admin.key"), "--admin", rid.String())
	h.hubs = fakeHubs{"hub-a": h.path("a")}
	args := []string{"roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", keyIDOf(t, h, "admin.key"), "--resign-key", h.path("resigner.key"),
		"--keep-node", shownID(t, h, "admin.key", "hub-a")}
	if _, err := h.run("", args...); err == nil || !strings.Contains(err.Error(), rid.String()) {
		t.Fatalf("the pulled revocation of the rogue admin was not put to a decision: %v", err)
	}
	h.must("", append(args, "--keep", shownID(t, h, "admin.key", rid.String()))...)
	rk, _ := rootKey("scope-a", root)
	r, _ := roster.Load(rk, union(t, h.path("a"), h.path("roster")), h.now.UnixMilli())
	if r.IsAdmin(rid) {
		t.Fatal("the rogue admin is valid on what the hubs hold")
	}
}

// A hub that cannot be reached refuses the run; --offline-i-know plans on
// what was pulled and says so before and after.
func TestUnreachableHubNeedsOffline(t *testing.T) {
	h, root := withHub(t)
	addAdmin(t, h, "b.key")
	h.hubs = fakeHubs{"hub-a": ""}
	args := []string{"roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", keyIDOf(t, h, "b.key")}
	if _, err := h.run("", args...); err == nil || !strings.Contains(err.Error(), "hub-a (connection refused)") {
		t.Fatalf("want a refusal naming hub-a, got %v", err)
	}
	if !loadDir(t, h, root).IsAdmin(idOf(t, h, "b.key")) {
		t.Fatal("something was written on the refusal")
	}
	out := h.must("", append(args, "--offline-i-know")...)
	if strings.Count(out, "WARNING") != 2 {
		t.Fatalf("want the offline warning before and after:\n%s", out)
	}
}

// Pulled records are kept only when they verify, and a record whose
// signer's record comes later in the hub's roster is still kept.
func TestPullVerifiesAndOrdersRecords(t *testing.T) {
	h, root := withHub(t)
	copyDir(t, h.path("roster"), h.path("hub"))
	addAdminIn(t, h, "late.key", h.path("hub"))
	late, _ := idkey.LoadIdentityKey(h.path("late.key"))
	stranger, _ := idkey.GenerateKey()
	for _, k := range []*idkey.PrivateKey{late, stranger} {
		id := k.PublicKey().KeyID()
		sr, _ := roster.Sign(k, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
			Scope: "scope-a", KeyId: id[:]}) // a self-revocation: harmless, but it must verify to be kept
		if err := (rosterdir.Dir{Path: h.path("hub")}).Put(rosterdir.RevokedKey(id, id, sr.GetRecord()), sr); err != nil {
			t.Fatal(err)
		}
	}
	rk, _ := rootKey("scope-a", root)
	if err := pullHubs(env{stdout: &strings.Builder{}, now: h.harnessNow}, reversed{fakeHubs{"hub-a": h.path("hub")}}, rk,
		rosterdir.Dir{Path: h.path("roster")}, false); err != nil {
		t.Fatal(err)
	}
	snap, _ := rosterdir.Dir{Path: h.path("roster")}.Snapshot()
	lateID, strangerID := late.PublicKey().KeyID(), stranger.PublicKey().KeyID()
	if !slices.ContainsFunc(snap.Keys, func(k string) bool { return strings.HasPrefix(k, rosterdir.RevokedPrefix(lateID, lateID)) }) {
		t.Error("a revocation signed by an admin whose record came later was not kept")
	}
	if slices.ContainsFunc(snap.Keys, func(k string) bool { return strings.Contains(k, strangerID.String()) }) {
		t.Error("a record signed by an unknown key was kept")
	}
}

// The conflict key's hash is 32 hex digits, the first 16 bytes of sha256.
func TestConflictHashIs32HexDigits(t *testing.T) {
	if h := recordHash(&thalmeshv1.SignedRecord{Record: []byte("record")}); len(h) != 32 {
		t.Fatalf("hash %q has %d hex digits, want 32", h, len(h))
	}
}

// A newer scope record pulled from hub-a lists hub-b: hub-b is pulled too,
// and its record of a revocation reaches the directory.
func TestPullFollowsANewerHubList(t *testing.T) {
	h, root := withHub(t)
	if _, err := h.pair(root, "hub-b", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	copyDir(t, h.path("roster"), h.path("a"))
	h.must("", "roster", "set-hubs", "--dir", h.path("a"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--hub", "hub-a", "--hub", "hub-b")
	copyDir(t, h.path("roster"), h.path("b"))
	h.must("", "roster", "revoke", "--dir", h.path("b"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("admin.key"), "--node", "hub-b")
	rk, _ := rootKey("scope-a", root)
	hubs := fakeHubs{"hub-a": h.path("a"), "hub-b": h.path("b")}
	if err := pullHubs(env{stdout: &strings.Builder{}, now: h.harnessNow}, hubs, rk, rosterdir.Dir{Path: h.path("roster")}, false); err != nil {
		t.Fatal(err)
	}
	r := loadDir(t, h, root)
	if _, ok := r.Node("hub-b"); ok {
		t.Fatal("hub-b's revocation, held only by hub-b, was not pulled")
	}
	if got := r.ScopeRecord().GetHubs(); len(got) != 2 {
		t.Fatalf("the newer scope record is not the current one: hubs %v", got)
	}
}

// A newer record pulled for a key replaces the older one under its own
// key; no conflict.* copies pile up.
func TestPullStoresANewerRecordUnderItsKey(t *testing.T) {
	h, root := withHub(t)
	copyDir(t, h.path("roster"), h.path("a"))
	h.now = h.now.Add(time.Minute)
	h.must("", "roster", "add-admin", "--dir", h.path("a"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", adminPubOf(t, h, "admin.key"), "--label", "renamed", "--nats-user", natsUserFor("admin.key"))
	rk, _ := rootKey("scope-a", root)
	if err := pullHubs(env{stdout: &strings.Builder{}, now: h.harnessNow}, fakeHubs{"hub-a": h.path("a")}, rk,
		rosterdir.Dir{Path: h.path("roster")}, false); err != nil {
		t.Fatal(err)
	}
	snap, _ := rosterdir.Dir{Path: h.path("roster")}.Snapshot()
	for _, k := range snap.Keys {
		if strings.HasPrefix(k, "conflict.") {
			t.Fatalf("a newer admin record went to %s instead of its own key", k)
		}
	}
	got, _ := rosterdir.Dir{Path: h.path("roster")}.Get(rosterdir.AdminKey(idOf(t, h, "admin.key")))
	var a thalmeshv1.AdminRecord
	if proto.Unmarshal(got.GetRecord(), &a) != nil || a.GetLabel() != "renamed" {
		t.Fatalf("admin.<id> holds %q, not the newer record", a.GetLabel())
	}
}

func adminPubOf(t *testing.T, h *harness, file string) string {
	k, err := idkey.LoadIdentityKey(h.path(file))
	if err != nil {
		t.Fatal(err)
	}
	return hex.EncodeToString(k.PublicKey().Bytes())
}
