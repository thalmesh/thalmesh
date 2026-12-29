package main

import (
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
	if _, err := revokeAs(h, root, "root.key", a.String(), "--keep-claim", "h=new@2"); err == nil || !strings.Contains(err.Error(), "--resign-key") {
		t.Fatalf("kept without a re-signing admin: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", a.String(), "--keep-claim", "h=new@2", "--resign-key", h.path("b.key")); err != nil {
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
	if _, err := revokeAs(h, root, "root.key", a, "--drop-claim", "h=new@2"); err == nil || !strings.Contains(err.Error(), "no host's scheduler depends") {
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
	if _, err := revokeAs(h, root, "root.key", c, "--drop-node", "h", "--keep-claim", "h=new@1", "--resign-key", h.path("b.key")); err == nil {
		t.Fatal("kept the claim of a dropped host")
	}
	if _, err := revokeAs(h, root, "root.key", c, "--keep-node", "h", "--keep-claim", "h=new@1", "--resign-key", h.path("b.key")); err != nil {
		t.Fatal(err)
	}
	wantClaim(t, h, root, "new", 1)
}

func TestClaimsThatCannotBeKept(t *testing.T) {
	h, root := claimScope(t)
	a := idOf(t, h, "a.key").String()
	keep := func(id string) []string { return []string{"--keep-claim", id, "--resign-key", h.path("c.key")} }
	putClaim(t, h, "a.key", "new", 2)
	putClaim(t, h, "b.key", "old", 2)
	if _, err := revokeAs(h, root, "root.key", a, keep("h=CONFLICT@2")...); err == nil || !strings.Contains(err.Error(), "none to keep") {
		t.Fatalf("kept a conflict: %v", err)
	}
	putClaim(t, h, "a.key", "new", highEpoch)
	if _, err := revokeAs(h, root, "root.key", a, keep("h=new@4294967296")...); err == nil || !strings.Contains(err.Error(), "honest use never reaches") {
		t.Fatalf("kept a claim nobody can exceed: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", a, "--drop-all-claims"); err != nil {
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
	if _, err := revokeAs(h, root, "root.key", a, append(base, "--keep-claim", "h=new@2")...); err == nil || !strings.Contains(err.Error(), "scheduler revived, epoch 3") {
		t.Fatalf("kept a claim that a revived admin's exceeds: %v", err)
	}
	if _, err := revokeAs(h, root, "root.key", a, append(base[:4:4], "--drop-claim", "h=new@2")...); err != nil {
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

// Between the run that showed the claims and the one that decides, the admin
// being revoked writes another claim. The answer was not about that one.
func TestAKeptClaimIsTheOneShown(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "good", 2)
	a := idOf(t, h, "a.key")
	out, err := revokeAs(h, root, "root.key", a.String())
	if err == nil || !strings.Contains(out, "h=good@2: h has scheduler good, epoch 2") {
		t.Fatalf("the claim is not listed by its content: %v\n%s", err, out)
	}
	putClaim(t, h, "a.key", "evil", 3)
	for _, flag := range []string{"--keep-claim", "--drop-claim"} {
		_, err := revokeAs(h, root, "root.key", a.String(), flag, "h=good@2", "--resign-key", h.path("b.key"))
		if err == nil || !strings.Contains(err.Error(), "not one of the listed ids (h=evil@3)") {
			t.Fatalf("%s took an answer for another claim: %v", flag, err)
		}
	}
	if !loadDir(t, h, root).IsAdmin(a) {
		t.Fatal("a refused run wrote something")
	}
	if _, err := revokeAs(h, root, "root.key", a.String(), "--keep-all-claims"); err == nil {
		t.Fatal("there is a flag that keeps claims unseen")
	}
}

// A stop before the admin's own revocation leaves the kept claims in place;
// the next run says that they stay and goes through.
func TestRerunAfterAStopWithAKeptClaim(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "new", 2)
	p := plannerFor(t, h, root, "a.key")
	out := &strings.Builder{}
	p.e = env{stdout: out}
	p.f = revokeFlags{scope: "scope-a", reason: "retired", keepClaim: multi{"h=new@2"}, resignKey: h.path("b.key")}
	plan, err := p.plan()
	if err != nil {
		t.Fatal(err)
	}
	own := p.revocationOf(t, p.id)
	if len(plan) != 2 || plan[1].key != own.key {
		t.Fatalf("the admin's own revocation is not the last of the plan: %d writes", len(plan))
	}
	putRecord(t, h, plan[0].key, plan[0].rec)
	got, err := revokeAs(h, root, "root.key", p.id.String(), "--drop-all-claims")
	if err != nil || !strings.Contains(got, "h keeps scheduler new, epoch 2, which another admin signed too") {
		t.Fatalf("%v\n%s", err, got)
	}
	wantClaim(t, h, root, "new", 2)
}

// The re-signing admin c comes back through this very run, and with it a
// higher claim that hubs would keep.
func TestAReSignersHigherClaimRefusesTheKeep(t *testing.T) {
	h, root := setup(t)
	for _, k := range []string{"a.key", "b.key", "c.key"} {
		addAdmin(t, h, k)
	}
	n, _ := signNode(t, h, "b.key", "h", 1, "h")
	putRecord(t, h, rosterdir.NodeKey("h"), n)
	putClaim(t, h, "a.key", "new", 2)
	putClaim(t, h, "c.key", "new", 5)
	a, c := idOf(t, h, "a.key").String(), idOf(t, h, "c.key").String()
	if _, err := revokeAs(h, root, "a.key", c, "--drop-all-claims"); err != nil {
		t.Fatal(err)
	}
	_, err := revokeAs(h, root, "root.key", a, "--drop", c, "--allow-revive", c, "--resign-key", h.path("c.key"), "--keep-claim", "h=new@2")
	if err == nil || !strings.Contains(err.Error(), "signed a higher claim") {
		t.Fatalf("a lower claim replaced the re-signer's own: %v", err)
	}
}

// h follows b's claim; the revoked admin a signed none. That b's is exceeded
// by the revived c is announced, not asked.
func TestAChangeWithoutTheAdminsClaimIsOnlyAnnounced(t *testing.T) {
	h, root := setup(t)
	for _, k := range []string{"a.key", "b.key", "c.key"} {
		addAdmin(t, h, k)
	}
	n, _ := signNode(t, h, "b.key", "h", 1, "h")
	putRecord(t, h, rosterdir.NodeKey("h"), n)
	putClaim(t, h, "b.key", "now", 2)
	putClaim(t, h, "c.key", "revived", 3)
	a, c := idOf(t, h, "a.key").String(), idOf(t, h, "c.key").String()
	if _, err := revokeAs(h, root, "a.key", c, "--drop-all-claims"); err != nil {
		t.Fatal(err)
	}
	out, err := revokeAs(h, root, "root.key", a, "--drop", c, "--allow-revive", c)
	if err != nil || !strings.Contains(out, "note: h now has scheduler revived, epoch 3 (before: scheduler now, epoch 2)") {
		t.Fatalf("%v\n%s", err, out)
	}
}

// The revoked admin had revoked h and claimed it: h comes back on an older
// claim, and the run names the one that is lost.
func TestARevivedHostsLostClaimIsNamed(t *testing.T) {
	h, root := claimScope(t)
	n, k := signNode(t, h, "c.key", "h", 1, "h")
	putRecord(t, h, rosterdir.NodeKey("h"), n)
	putClaim(t, h, "b.key", "old", 1)
	putClaim(t, h, "a.key", "new", 2)
	putRevocation(t, h, "a.key", k.PublicKey().KeyID(), "h")
	out, err := revokeAs(h, root, "root.key", idOf(t, h, "a.key").String(), "--drop-all-revocations", "--allow-revive", "h")
	if err != nil || !strings.Contains(out, "the revoked admin's claim for it (scheduler new, epoch 2) lapses") {
		t.Fatalf("%v\n%s", err, out)
	}
}

// Running a revocation again says nothing false: h was valid all along, and
// the revoked admin did not sign the claim h follows.
func TestARerunSaysNothingFalse(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "new", 2)
	a := idOf(t, h, "a.key").String()
	if _, err := revokeAs(h, root, "root.key", a, "--drop-all-claims"); err != nil {
		t.Fatal(err)
	}
	putClaim(t, h, "b.key", "mine", 1)
	out, err := revokeAs(h, root, "root.key", a)
	if err != nil || strings.Contains(out, "note:") {
		t.Fatalf("%v\n%s", err, out)
	}
}
