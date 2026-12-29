package main

import (
	"os"
	"strings"
	"testing"
)

// --peer-nats-user lands in the hub's node record and survives re-enrolment.
func TestPeerUserFlag(t *testing.T) {
	h, root := setup(t)
	peer := "U" + strings.Repeat("P", 55)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub", "--peer-nats-user", peer); err != nil {
		t.Fatal(err)
	}
	if n, ok := loadDir(t, h, root).Node("hub-a"); !ok || n.Record.GetPeerNatsUser() != peer {
		t.Fatal("peer user not set")
	}
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub", "--re-enrol"); err != nil {
		t.Fatal(err)
	}
	if n, ok := loadDir(t, h, root).Node("hub-a"); !ok || n.Record.GetPeerNatsUser() != peer {
		t.Fatal("peer user lost on re-enrolment")
	}
}

// R3-4: a --peer-nats-user equal to another node's NATS user would evict
// that node: refused, nothing written.
func TestPeerUserCollisionRefused(t *testing.T) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	if _, err := h.pair(root, "node-b", "y"); err != nil {
		t.Fatal(err)
	}
	nb, _ := loadDir(t, h, root).Node("node-b")
	if _, err := h.pair(root, "hub-z", "y", "--role", "hub", "--peer-nats-user", nb.Record.GetNatsUser()); err == nil {
		t.Fatal("colliding peer user accepted")
	}
	r := loadDir(t, h, root)
	if _, ok := r.Node("node-b"); !ok {
		t.Fatal("node-b lost")
	}
	if _, ok := r.Node("hub-z"); ok {
		t.Fatal("hub-z written")
	}
}

// R3-5: re-enrolling a hub without the hub role drops its peer user, and
// the node stays valid.
func TestReEnrolWithoutHubRoleDropsPeerUser(t *testing.T) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	peer := "U" + strings.Repeat("P", 55)
	if _, err := h.pair(root, "relay-x", "y", "--role", "hub", "--peer-nats-user", peer); err != nil {
		t.Fatal(err)
	}
	if _, err := h.pair(root, "relay-x", "y", "--role", "assistant", "--re-enrol"); err != nil {
		t.Fatal(err)
	}
	n, ok := loadDir(t, h, root).Node("relay-x")
	if !ok || n.Record.GetPeerNatsUser() != "" {
		t.Fatalf("relay-x valid %v, peer user %q", ok, n.Record.GetPeerNatsUser())
	}
}

// A finish refused because a hub is missing writes nothing.
func TestRefusedFinishWritesNothing(t *testing.T) {
	h, root := setup(t)
	h.must("", "roster", "set-hubs", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--hub", "hub-a", "--hub", "hub-b")
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err == nil {
		t.Fatal("bundle with hub-b missing accepted")
	}
	if _, err := os.Stat(h.path("roster/node.hub-a")); err == nil {
		t.Fatal("refused finish left node.hub-a behind")
	}
}

// An unreadable file is reported and does not stop the others.
func TestUnreadableRosterFile(t *testing.T) {
	h, root := setup(t)
	if err := os.WriteFile(h.path("roster/node.junk"), []byte{0xff, 0xff, 0xff}, 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatalf("pairing next to a bad file: %v", err)
	}
	show := h.must("", "roster", "show", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root)
	if !strings.Contains(show, "unreadable node.junk") || !strings.Contains(show, "node hub-a") {
		t.Fatalf("show:\n%s", show)
	}
}

// The root cannot be added as an admin.
func TestRootNotAnAdmin(t *testing.T) {
	h, root := setup(t)
	if _, err := h.run("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a",
		"--root-key", h.path("root.key"), "--admin-pub", root, "--nats-user", natsUserFor("root.key")); err == nil {
		t.Fatal("root accepted as admin")
	}
}
