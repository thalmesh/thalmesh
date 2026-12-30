package main

import (
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

func TestRevokeAdminResigns(t *testing.T) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	addAdmin(t, h, "admin2.key")
	adminID := keyIDOf(t, h, "admin.key")
	if _, err := h.run("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", adminID); err == nil {
		t.Fatal("admin revoked without --resign-key")
	}
	h.must("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", adminID, "--resign-key", h.path("admin2.key"), "--keep-node", shownID(t, h, "admin.key", "hub-a"))
	show := h.must("", "roster", "show", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root)
	if !strings.Contains(show, "node hub-a") || strings.Contains(show, "rejected node.") {
		t.Fatalf("hub-a lost with its admin:\n%s", show)
	}
}

// A node revoked by an admin stays revoked when that admin is revoked
// (review finding: the node used to come back to life).
func TestRevokedAdminsNodeRevocationSurvives(t *testing.T) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	if _, err := h.pair(root, "node-b", "y"); err != nil {
		t.Fatal(err)
	}
	addAdmin(t, h, "admin2.key")
	n, _ := loadDir(t, h, root).Node("node-b")
	h.must("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("admin.key"), "--node", "node-b")
	args := []string{"roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", keyIDOf(t, h, "admin.key"), "--resign-key", h.path("admin2.key"),
		"--keep-node", shownID(t, h, "admin.key", "hub-a")}
	if _, err := h.run("", args...); err == nil || !strings.Contains(err.Error(), "--keep-revocation") {
		t.Fatalf("revoked without a decision on its node revocations: %v", err)
	}
	h.must("", append(args, "--keep-revocation", shownID(t, h, "admin.key", n.KeyID.String()))...)
	show := h.must("", "roster", "show", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root)
	if strings.Contains(show, "node node-b") || !strings.Contains(show, `node "node-b"`) || !strings.Contains(show, "node hub-a") {
		t.Fatalf("node-b resurrected or hub-a lost:\n%s", show)
	}
}

// A revoke-admin that stopped after re-signing can simply be run again.
func TestRevokeAdminRerunAfterStop(t *testing.T) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	addAdmin(t, h, "admin2.key")
	rk, _ := rootKey("scope-a", root)
	d := rosterdir.Dir{Path: h.path("roster")}
	r, _, snap, _ := d.Load(rk, h.now.UnixMilli())
	k1, _ := idkey.ParseKeyID(keyIDOf(t, h, "admin.key"))
	rootSigner, _ := idkey.LoadIdentityKey(h.path("root.key"))
	f := revokeFlags{scope: "scope-a", reason: "retired", resignKey: h.path("admin2.key"),
		keepNode: multi{shownID(t, h, "admin.key", "hub-a")}}
	plan, err := planAdminRevocation(f, rk, r, snap, k1, rootSigner, h.now.UnixMilli())
	if err != nil {
		t.Fatal(err)
	}
	for _, w := range plan[:len(plan)-1] { // a stop before the admin's own revocation
		if err := d.Put(w.key, w.rec); err != nil {
			t.Fatal(err)
		}
	}
	h.must("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", k1.String())
	if show := h.must("", "roster", "show", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root); !strings.Contains(show, "node hub-a") {
		t.Fatalf("hub-a lost:\n%s", show)
	}
}

// From the review probe TestProbeRetiringAdminResurrectsAdminItRevoked:
// honest B revoked compromised C; when the root retires B the tool refuses
// without a decision, --keep keeps C out, --drop lets C back.
func TestRootRetiringARevokerNeedsADecision(t *testing.T) {
	for _, decision := range []string{"keep", "drop"} {
		t.Run(decision, func(t *testing.T) {
			h, root := setup(t)
			addAdmin(t, h, "b.key")
			addAdmin(t, h, "c.key")
			c := idOf(t, h, "c.key")
			h.must("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
				"--signer-key", h.path("b.key"), "--admin", c.String())
			retire := []string{"roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
				"--signer-key", h.path("root.key"), "--admin", keyIDOf(t, h, "b.key")}
			if _, err := h.run("", retire...); err == nil || !strings.Contains(err.Error(), c.String()) {
				t.Fatalf("no decision accepted: %v", err)
			}
			args := append(retire, "--"+decision, shownID(t, h, "b.key", c.String()))
			if decision == "drop" { // C comes back: that must be named
				args = append(args, "--allow-revive", c.String())
			}
			h.must("", args...)
			r := loadDir(t, h, root)
			if r.IsAdmin(idOf(t, h, "b.key")) || r.IsAdmin(c) != (decision == "drop") {
				t.Fatalf("%s: B admin %v, C admin %v", decision, r.IsAdmin(idOf(t, h, "b.key")), r.IsAdmin(c))
			}
		})
	}
}

// From the review probe TestProbeRootRecoveryUnreachable: the root can
// revoke a compromised admin that revoked the others, and the others come
// back.
func TestRootRecovery(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "c.key")
	a, c := idOf(t, h, "admin.key"), idOf(t, h, "c.key")
	d := rosterdir.Dir{Path: h.path("roster")}
	put := func(signerFile string, target idkey.KeyID) {
		k, _ := idkey.LoadIdentityKey(h.path(signerFile))
		sr, err := roster.Sign(k, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{Scope: "scope-a", KeyId: target[:]})
		if err != nil {
			t.Fatal(err)
		}
		if err := d.Put(rosterdir.RevokedKey(target, k.PublicKey().KeyID(), sr.GetRecord()), sr); err != nil {
			t.Fatal(err)
		}
	}
	// Case 1: compromised C revokes A, the only other admin.
	put("c.key", a)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err == nil {
		t.Fatal("setup: A still approves")
	}
	h.must("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", c.String(), "--drop-all", "--allow-revive", a.String())
	if r := loadDir(t, h, root); !r.IsAdmin(a) || r.IsAdmin(c) {
		t.Fatal("case 1: A not back or C still admin")
	}
	// Case 2: A and E revoke each other; the root adds D and revokes E.
	addAdmin(t, h, "e.key")
	e := idOf(t, h, "e.key")
	put("admin.key", e)
	put("e.key", a)
	addAdmin(t, h, "d.key")
	h.must("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("root.key"), "--admin", e.String(), "--drop-all", "--resign-key", h.path("d.key"),
		"--allow-revive", a.String())
	if r := loadDir(t, h, root); !r.IsAdmin(a) || r.IsAdmin(e) || !r.IsAdmin(idOf(t, h, "d.key")) {
		t.Fatal("case 2: recovery did not bring A back")
	}
}

// revokeAs revokes an admin; the tests plan offline where hub-a is not
// enrolled (hubpull_test.go covers the pull).
func revokeAs(h *harness, root, signer, target string, extra ...string) (string, error) {
	args := []string{"roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path(signer), "--admin", target}
	return h.run("", append(args, extra...)...)
}

// R3-1: --keep C turns B's revocation of C into a root revocation, so C's
// own revocation of D stops counting and D would come back: refused unless
// --allow-revive names D; nothing is written on the refusal.
func TestKeepThatRevivesIsRefused(t *testing.T) {
	h, root := setup(t)
	for _, k := range []string{"b.key", "c.key", "d.key"} {
		addAdmin(t, h, k)
	}
	b, c, d := idOf(t, h, "b.key"), idOf(t, h, "c.key"), idOf(t, h, "d.key")
	if _, err := revokeAs(h, root, "c.key", d.String()); err != nil {
		t.Fatal(err)
	}
	if _, err := revokeAs(h, root, "b.key", c.String()); err != nil {
		t.Fatal(err)
	}
	keep := shownID(t, h, "b.key", c.String())
	_, err := revokeAs(h, root, "root.key", b.String(), "--keep", keep)
	if err == nil || !strings.Contains(err.Error(), d.String()) {
		t.Fatalf("revival of D not refused: %v", err)
	}
	if r := loadDir(t, h, root); !r.IsAdmin(b) || r.IsAdmin(d) {
		t.Fatal("a refused run wrote something")
	}
	if _, err := revokeAs(h, root, "root.key", b.String(), "--keep", keep, "--allow-revive", d.String()); err != nil {
		t.Fatal(err)
	}
	if r := loadDir(t, h, root); r.IsAdmin(b) || r.IsAdmin(c) || !r.IsAdmin(d) {
		t.Fatal("named revival not applied as planned")
	}
}

// R3-2: after a stopped --keep run, --drop cannot undo the stored root
// revocation: refused, saying what is stored.
func TestDropAfterStoppedKeepIsRefused(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	b, c := idOf(t, h, "b.key"), idOf(t, h, "c.key")
	if _, err := revokeAs(h, root, "b.key", c.String()); err != nil {
		t.Fatal(err)
	}
	rk, _ := rootKey("scope-a", root)
	dd := rosterdir.Dir{Path: h.path("roster")}
	r, _, snap, _ := dd.Load(rk, h.now.UnixMilli())
	rootSigner, _ := idkey.LoadIdentityKey(h.path("root.key"))
	shown := shownID(t, h, "b.key", c.String())
	plan, err := planAdminRevocation(revokeFlags{scope: "scope-a", reason: "retired", keep: multi{shown}},
		rk, r, snap, b, rootSigner, h.now.UnixMilli())
	if err != nil {
		t.Fatal(err)
	}
	for _, w := range plan[:len(plan)-1] {
		if err := dd.Put(w.key, w.rec); err != nil {
			t.Fatal(err)
		}
	}
	_, err = revokeAs(h, root, "root.key", b.String(), "--drop", shown, "--allow-revive", c.String())
	if err == nil || !strings.Contains(err.Error(), "the root already revoked") {
		t.Fatalf("--drop after a stored keep: %v", err)
	}
	out, err := revokeAs(h, root, "root.key", b.String(), "--keep", shown)
	if err != nil || !strings.Contains(out, "already revoked by the root") {
		t.Fatalf("rerun with --keep: %v %q", err, out)
	}
}

// R3-3: recovering from a compromised admin re-signs only the nodes the
// operator keeps; without a decision the run is refused.
func TestRecoveryKeepsOnlyChosenNodes(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	bk, _ := idkey.LoadIdentityKey(h.path("b.key"))
	put := func(id, mailbox, user string) {
		k, _ := idkey.GenerateKey()
		kid := k.PublicKey().KeyID()
		sr, _ := roster.Sign(bk, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
			Scope: "scope-a", NodeId: id, Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
			IdentityPublicKey: k.PublicKey().Bytes(), KeyId: kid[:], Mailbox: mailbox,
			NatsUser: "U" + strings.Repeat(user, 55), RolesAllowed: []string{"assistant"}, EnrolledAtUnixMs: 1})
		if err := (rosterdir.Dir{Path: h.path("roster")}).Put(rosterdir.NodeKey(id), sr); err != nil {
			t.Fatal(err)
		}
	}
	put("rogue", "roguemailboxaaaaaaaa", "R")
	put("honest", "honestmailboxaaaaaaa", "O")
	bid := keyIDOf(t, h, "b.key")
	if _, err := revokeAs(h, root, "root.key", bid, "--reason", "compromised", "--resign-key", h.path("c.key")); err == nil {
		t.Fatal("revocation without node decisions accepted")
	}
	if _, err := revokeAs(h, root, "root.key", bid, "--reason", "compromised", "--resign-key", h.path("c.key"),
		"--keep-node", shownID(t, h, "b.key", "honest"), "--drop-node", shownID(t, h, "b.key", "rogue")); err != nil {
		t.Fatal(err)
	}
	r := loadDir(t, h, root)
	if _, ok := r.Node("rogue"); ok {
		t.Error("a dropped node of the compromised admin is valid")
	}
	if _, ok := r.Node("honest"); !ok {
		t.Error("a kept node is not valid")
	}
}

// --keep/--drop are refused when the signer is not the root, and unlisted
// ids are refused.
func TestKeepDropFlagRefusals(t *testing.T) {
	h, root := setup(t)
	addAdmin(t, h, "b.key")
	addAdmin(t, h, "c.key")
	c := idOf(t, h, "c.key")
	if _, err := revokeAs(h, root, "b.key", c.String(), "--keep", c.String()); err == nil {
		t.Fatal("--keep accepted with an admin as signer")
	}
	if _, err := revokeAs(h, root, "root.key", c.String(), "--drop", strings.Repeat("ab", 16)); err == nil {
		t.Fatal("--drop of an unlisted id accepted")
	}
}

func TestRevokeNode(t *testing.T) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	if _, err := h.pair(root, "node-b", "y"); err != nil {
		t.Fatal(err)
	}
	h.must("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("admin.key"), "--node", "node-b", "--reason", "lost")
	show := h.must("", "roster", "show", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root)
	if strings.Contains(show, "node node-b") || !strings.Contains(show, `node "node-b" REVOCATION_REASON_LOST`) {
		t.Fatalf("after revoke:\n%s", show)
	}
}
