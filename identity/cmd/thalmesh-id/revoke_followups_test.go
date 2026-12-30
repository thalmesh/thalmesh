package main

import (
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// A enrols node n and revokes it. The node is already invalid; the plan
// says so in its own section instead of losing it silently, and it cannot
// be kept.
func TestNodeEnrolledAndRevokedBySameAdminIsListedAsLost(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "a.key")
	addAdmin(t, h, "c.key")
	nr, k := signNode(t, h, "a.key", "n", 1, "n")
	putRecord(t, h, rosterdir.NodeKey("n"), nr)
	putRevocation(t, h, "a.key", k.PublicKey().KeyID(), "n")
	a := idOf(t, h, "a.key")
	_, err := revokeAs(h, root, "root.key", a.String(), "--resign-key", h.path("c.key"),
		"--keep-node", shownID(t, h, "a.key", "n"), "--drop-all-revocations")
	want := "--keep-node n: n is not restorable here"
	if err == nil || !strings.Contains(err.Error(), want) || !strings.Contains(err.Error(), "pair it again with a new key") {
		t.Fatalf("--keep-node n not refused: %v", err)
	}
	if !loadDir(t, h, root).IsAdmin(a) {
		t.Fatal("a refused run wrote something")
	}
	out, err := revokeAs(h, root, "root.key", a.String(), "--resign-key", h.path("c.key"), "--drop-all-revocations")
	if err != nil {
		t.Fatal(err)
	}
	line := "lost, not restorable here: n (key " + k.PublicKey().KeyID().String() + "), enrolled and revoked by " + a.String() +
		"; pair it again with a new key after this revocation"
	if !strings.Contains(out, line) {
		t.Fatalf("plan does not list the lost node:\n%s", out)
	}
	if loadDir(t, h, root).IsAdmin(a) {
		t.Fatal("the admin is still valid")
	}
}

// A node that is valid on another key is not lost, whatever A revoked.
func TestNodeValidElsewhereIsNotListedAsLost(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "a.key")
	addAdmin(t, h, "c.key")
	old, oldKey := signNode(t, h, "a.key", "n", 1, "o")
	putRecord(t, h, "conflict.old", old)
	putRevocation(t, h, "a.key", oldKey.PublicKey().KeyID(), "n")
	cur, _ := signNode(t, h, "c.key", "n", 2, "p")
	putRecord(t, h, rosterdir.NodeKey("n"), cur)
	out, err := revokeAs(h, root, "root.key", idOf(t, h, "a.key").String(), "--resign-key", h.path("c.key"), "--drop-all-revocations")
	if err != nil || strings.Contains(out, "lost, not restorable") {
		t.Fatalf("a valid node listed as lost: %v\n%s", err, out)
	}
}

// B revoked C, who enrolled m: dropping that revocation makes C and m valid
// again. No keep or drop answers for that, so --allow-revive must.
func TestReviveCheckEndToEnd(t *testing.T) {
	h, root := setup(t)
	for _, k := range []string{"b.key", "c.key", "d.key"} {
		addAdmin(t, h, k)
	}
	b, c := idOf(t, h, "b.key"), idOf(t, h, "c.key")
	if _, err := revokeAs(h, root, "b.key", c.String()); err != nil {
		t.Fatal(err)
	}
	m, _ := signNode(t, h, "c.key", "m", 1, "m")
	putRecord(t, h, rosterdir.NodeKey("m"), m)
	n1, _ := signNode(t, h, "b.key", "n1", 1, "n")
	putRecord(t, h, rosterdir.NodeKey("n1"), n1)
	base := []string{"--resign-key", h.path("d.key"), "--keep-node", shownID(t, h, "b.key", "n1"),
		"--drop", shownID(t, h, "b.key", c.String())}
	_, err := revokeAs(h, root, "root.key", b.String(), base...)
	if err == nil || !strings.Contains(err.Error(), "node m") || !strings.Contains(err.Error(), "--allow-revive <id>") {
		t.Fatalf("revival of m not refused with --allow-revive: %v", err)
	}
	if !loadDir(t, h, root).IsAdmin(b) {
		t.Fatal("a refused run wrote something")
	}
	_, err = revokeAs(h, root, "root.key", b.String(), append(base, "--allow-revive", c.String(), "--allow-revive", "m", "--allow-revive", "n1")...)
	if err == nil || !strings.Contains(err.Error(), "does not make n1 valid again") {
		t.Fatalf("--allow-revive of a node the plan does not revive: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", b.String(), append(base, "--allow-revive", c.String(), "--allow-revive", "m")...); err != nil {
		t.Fatal(err)
	}
	r := loadDir(t, h, root)
	if _, ok := r.Node("m"); !ok || r.IsAdmin(b) || !r.IsAdmin(c) {
		t.Fatal("named revival not applied as planned")
	}
}
