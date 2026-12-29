package main

import (
	"math"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// a moved h from b's scheduler to another; revoking a would bring b's older
// claim back, so the operator has to say what happens, and sees it.
func TestRevokeAsksAboutClaims(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "b.key", "old", 1)
	putClaim(t, h, "a.key", "new", 2)
	a := idOf(t, h, "a.key")
	out, err := revokeAs(h, root, "root.key", a.String())
	if err == nil || !strings.Contains(err.Error(), "--keep-claim <id> or --drop-claim <id>") || !loadDir(t, h, root).IsAdmin(a) {
		t.Fatalf("no decision asked: %v", err)
	}
	if !strings.Contains(out, "h has scheduler new, epoch 2; if dropped: scheduler old, epoch 1") {
		t.Fatalf("the plan does not say what dropping does:\n%s", out)
	}
	if _, err := revokeAs(h, root, "root.key", a.String(), "--keep-claim", "h"); err == nil || !strings.Contains(err.Error(), "--resign-key") {
		t.Fatalf("kept without a re-signing admin: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", a.String(), "--keep-claim", "h", "--resign-key", h.path("b.key")); err != nil {
		t.Fatal(err)
	}
	wantClaim(t, h, root, "new", 2)
	if loadDir(t, h, root).IsAdmin(a) {
		t.Fatal("the admin is still valid")
	}
	// Again: the kept claim is b's now, so there is nothing left to decide.
	if _, err := revokeAs(h, root, "root.key", a.String()); err != nil {
		t.Fatal(err)
	}
}

func TestADroppedClaimLapses(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "b.key", "old", 1)
	putClaim(t, h, "a.key", "new", 2)
	if _, err := revokeAs(h, root, "root.key", idOf(t, h, "a.key").String(), "--drop-all-claims"); err != nil {
		t.Fatal(err)
	}
	wantClaim(t, h, root, "old", 1)
}

// Claims that do not decide anything are not asked about, and naming them is
// refused.
func TestClaimsWithoutEffectAreNotAsked(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "old", 1)
	putClaim(t, h, "a.key", "new", 2)
	putClaim(t, h, "b.key", "new", 2) // the same claim by another admin
	a := idOf(t, h, "a.key").String()
	if _, err := revokeAs(h, root, "root.key", a, "--drop-claim", "h"); err == nil || !strings.Contains(err.Error(), "no host's scheduler depends") {
		t.Fatalf("--drop-claim of an undecided host: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", a); err != nil {
		t.Fatal(err)
	}
	wantClaim(t, h, root, "new", 2)
}

// The revoked admin enrolled the host too: once the node is dropped its claim
// is no question any more.
func TestADroppedHostHasNoClaimToDecide(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "c.key", "new", 1)
	c := idOf(t, h, "c.key").String()
	if _, err := revokeAs(h, root, "root.key", c, "--drop-node", "h", "--keep-claim", "h", "--resign-key", h.path("b.key")); err == nil {
		t.Fatal("kept the claim of a dropped host")
	}
	if _, err := revokeAs(h, root, "root.key", c, "--keep-node", "h", "--keep-claim", "h", "--resign-key", h.path("b.key")); err != nil {
		t.Fatal(err)
	}
	wantClaim(t, h, root, "new", 1)
}

func TestClaimsThatCannotBeKept(t *testing.T) {
	h, root := claimScope(t)
	a := idOf(t, h, "a.key").String()
	keep := []string{"--keep-claim", "h", "--resign-key", h.path("c.key")}
	putClaim(t, h, "a.key", "new", 2)
	putClaim(t, h, "b.key", "old", 2)
	if _, err := revokeAs(h, root, "root.key", a, keep...); err == nil || !strings.Contains(err.Error(), "conflict") {
		t.Fatalf("kept a conflict: %v", err)
	}
	putClaim(t, h, "a.key", "new", math.MaxUint64)
	if _, err := revokeAs(h, root, "root.key", a, keep...); err == nil || !strings.Contains(err.Error(), "last epoch") {
		t.Fatalf("kept a claim nobody can exceed: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", a, "--drop-claim", "h"); err != nil {
		t.Fatal(err)
	}
	wantClaim(t, h, root, "old", 2)
}

// a revoked b, whose higher claim counts again once a's revocation lapses:
// a's own claim cannot be kept below it, and the change is announced.
func TestARevivedAdminBringsItsClaims(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "new", 2)
	putClaim(t, h, "b.key", "revived", 3)
	a, b := idOf(t, h, "a.key").String(), idOf(t, h, "b.key").String()
	if _, err := revokeAs(h, root, "a.key", b, "--drop-all-claims"); err != nil {
		t.Fatal(err)
	}
	wantClaim(t, h, root, "new", 2)
	base := []string{"--drop", b, "--allow-revive", b, "--resign-key", h.path("c.key")}
	if _, err := revokeAs(h, root, "root.key", a, append(base, "--keep-claim", "h")...); err == nil || !strings.Contains(err.Error(), "scheduler revived, epoch 3") {
		t.Fatalf("kept a claim that a revived admin's exceeds: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", a, append(base[:4:4], "--drop-claim", "h")...); err != nil {
		t.Fatal(err)
	}
	wantClaim(t, h, root, "revived", 3)
}

// A host that a revoked admin had revoked comes back with the claim another
// admin made for it; nothing asks, so the run says it.
func TestARevivedHostsClaimIsAnnounced(t *testing.T) {
	h, root := claimScope(t)
	n, k := signNode(t, h, "c.key", "h", 1, "h")
	putRecord(t, h, rosterdir.NodeKey("h"), n)
	putClaim(t, h, "b.key", "other", 1)
	putRevocation(t, h, "a.key", k.PublicKey().KeyID(), "h")
	out, err := revokeAs(h, root, "root.key", idOf(t, h, "a.key").String(), "--drop-all-revocations", "--allow-revive", "h")
	if err != nil || !strings.Contains(out, "note: h now has scheduler other, epoch 1 (before: no claim)") {
		t.Fatalf("%v\n%s", err, out)
	}
}
