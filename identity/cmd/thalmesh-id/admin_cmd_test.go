package main

import (
	"encoding/hex"
	"slices"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// A re-issued admin record is the newest (issued_at rises even on an
// unchanged clock), so it wins once hubs hold an older copy too.
func TestAddAdminReissueWins(t *testing.T) {
	h, root := setup(t)
	pub := field(t, h.must("", "keygen", "--out", h.path("x.key")), "public_key")
	add := func(label string, extra ...string) {
		args := []string{"roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key",
			h.path("root.key"), "--admin-pub", pub, "--label", label}
		h.must("", append(args, extra...)...)
	}
	add("approver", "--nats-user", "U"+strings.Repeat("L", 55))
	copyDir(t, h.path("roster"), h.path("old"))
	add("aaa-newer", "--nats-user", "U"+strings.Repeat("L", 55))
	add("zzz-newest", "--nats-user", "U"+strings.Repeat("N", 55))
	rk, _ := rootKey("scope-a", root)
	r, _ := roster.Load(rk, union(t, h.path("old"), h.path("roster")), h.now.UnixMilli())
	if got := r.AdminNATSUsers(); !slices.Contains(got, "U"+strings.Repeat("N", 55)) || slices.Contains(got, "U"+strings.Repeat("L", 55)) {
		t.Fatalf("the newest admin record does not win: admin users %v", got)
	}
	snap, _ := rosterdir.Dir{Path: h.path("roster")}.Snapshot()
	for _, sr := range snap.Records {
		var a thalmeshv1.AdminRecord
		if sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_ADMIN && proto.Unmarshal(sr.GetRecord(), &a) == nil &&
			a.GetIssuedAtUnixMs() < h.now.UnixMilli() {
			t.Fatalf("admin record %q issued_at %d, before the clock", a.GetLabel(), a.GetIssuedAtUnixMs())
		}
	}
}

func TestAddAdminRefusesABadNATSUser(t *testing.T) {
	h, _ := setup(t)
	pub := field(t, h.must("", "keygen", "--out", h.path("x.key")), "public_key")
	_, err := h.run("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key",
		h.path("root.key"), "--admin-pub", pub, "--nats-user", "not-an-nkey")
	if err == nil || !strings.Contains(err.Error(), "not a user nkey") {
		t.Fatalf("want a refusal of the NATS user, got %v", err)
	}
}

// enrolledHub is setup with hub-a enrolled by admin.key.
func enrolledHub(t *testing.T) (*harness, string) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	return h, root
}

// add-admin refuses a nats_user another admin holds: A2 would refuse both
// admins, and every node the existing one enrolled with them.
func TestAddAdminRefusesAnotherAdminsNATSUser(t *testing.T) {
	h, root := enrolledHub(t)
	user := "U" + strings.Repeat("A", 55)
	adminPub := func(f string) string { return field(t, h.must("", "keygen", "--out", h.path(f)), "public_key") }
	h.must("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", adminPub("b.key"), "--nats-user", user)
	_, err := h.run("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", adminPub("c.key"), "--nats-user", user)
	if err == nil || !loadDir(t, h, root).IsAdmin(idOf(t, h, "b.key")) {
		t.Fatalf("add-admin took another admin's nats_user: %v", err)
	}
}

// add-admin refuses a hub's nats_user: N4 would evict the hub.
func TestAddAdminRefusesAHubsNATSUser(t *testing.T) {
	h, root := enrolledHub(t)
	hub, _ := loadDir(t, h, root).Node("hub-a")
	pub := field(t, h.must("", "keygen", "--out", h.path("b.key")), "public_key")
	_, err := h.run("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", pub, "--nats-user", hub.Record.GetNatsUser())
	if _, ok := loadDir(t, h, root).Node("hub-a"); err == nil || !ok || !strings.Contains(err.Error(), "hub-a") {
		t.Fatalf("add-admin took hub-a's nats_user: %v", err)
	}
}

// A re-issue is newer than every stored copy, also one under a conflict key.
func TestAddAdminIsNewerThanAConflictCopy(t *testing.T) {
	h, _ := setup(t)
	k, _ := idkey.LoadIdentityKey(h.path("admin.key"))
	rootK, _ := idkey.LoadIdentityKey(h.path("root.key"))
	id := k.PublicKey().KeyID()
	ahead := h.now.UnixMilli() + 60_000
	sr, _ := roster.Sign(rootK, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
		Scope: "scope-a", AdminPublicKey: k.PublicKey().Bytes(), KeyId: id[:], Label: "copy", IssuedAtUnixMs: ahead})
	if err := (rosterdir.Dir{Path: h.path("roster")}).Put("conflict.copy", sr); err != nil {
		t.Fatal(err)
	}
	h.must("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", hex.EncodeToString(k.PublicKey().Bytes()), "--label", "re-issued", "--nats-user", natsUserFor("admin.key"))
	got, _ := rosterdir.Dir{Path: h.path("roster")}.Get(rosterdir.AdminKey(id))
	var a thalmeshv1.AdminRecord
	if proto.Unmarshal(got.GetRecord(), &a) != nil || a.GetIssuedAtUnixMs() <= ahead {
		t.Fatalf("re-issued at %d, not after the conflict copy's %d", a.GetIssuedAtUnixMs(), ahead)
	}
}
