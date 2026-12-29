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

// pullRecords merges recs into the roster directory as one hub's reply.
func pullRecords(t *testing.T, h *harness, root string, recs ...*thalmeshv1.SignedRecord) {
	t.Helper()
	rk, _ := rootKey("scope-a", root)
	m, err := newMerger(rosterdir.Dir{Path: h.path("roster")}, rk)
	if err != nil {
		t.Fatal(err)
	}
	if err := m.page(recs); err != nil {
		t.Fatal(err)
	}
	if err := m.finish(); err != nil {
		t.Fatal(err)
	}
}

// The algorithm is outside the signature. A hub that changes it must not make
// the pull replace a good claim by one that evaluation refuses; and a
// directory that holds such a copy takes the good one.
func TestPullRefusesAChangedAlgorithm(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "dispatcher", 1)
	good := signClaim(t, h, "a.key", "h", "dispatcher", 2)
	bad := proto.Clone(good.rec).(*thalmeshv1.SignedRecord)
	bad.Signature.Algorithm = 0
	pullRecords(t, h, root, bad)
	wantClaim(t, h, root, "dispatcher", 1)
	putRecord(t, h, good.key, bad)
	pullRecords(t, h, root, good.rec)
	wantClaim(t, h, root, "dispatcher", 2)
}

// a's key is an admin key in another scope too: its claim there says nothing
// here.
func TestPullRefusesAnotherScopesRecord(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "dispatcher", 1)
	a, _ := idkey.LoadIdentityKey(h.path("a.key"))
	other, err := claimWrite(a, "scope-b", roster.HostClaim{HostNode: "h", SchedulerRole: "dispatcher", Epoch: 9}, 1)
	if err != nil {
		t.Fatal(err)
	}
	pullRecords(t, h, root, other.rec)
	wantClaim(t, h, root, "dispatcher", 1)
}

// Hubs store no claim over 1 KiB, so one that only a hostile hub serves must
// not raise the epoch.
func TestPullRefusesAnOversizedClaim(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "dispatcher", 1)
	a, _ := idkey.LoadIdentityKey(h.path("a.key"))
	c := &thalmeshv1.SchedulerClaim{Scope: "scope-a", HostNodeId: "h", SchedulerRole: "dispatcher", Epoch: 9}
	c.ProtoReflect().SetUnknown(append([]byte{0xfa, 0x01, 0x80, 0x08}, make([]byte, 1024)...))
	big, err := roster.Sign(a, thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM, c)
	if err != nil {
		t.Fatal(err)
	}
	pullRecords(t, h, root, big)
	wantClaim(t, h, root, "dispatcher", 1)
}

// a is revoked and h was enrolled by c. A hub serves a newer record of h by
// a: h and its claim must stay, else a revocation would not ask about them.
func TestARevokedAdminsNodeRecordHidesNoHost(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "b.key", "dispatcher", 1)
	good, err := rosterdir.Dir{Path: h.path("roster")}.Get(rosterdir.NodeKey("h"))
	if err != nil {
		t.Fatal(err)
	}
	if _, err := revokeAs(h, root, "root.key", idOf(t, h, "a.key").String()); err != nil {
		t.Fatal(err)
	}
	newer, _ := signNode(t, h, "a.key", "h", 9, "x")
	pullRecords(t, h, root, newer)
	wantClaim(t, h, root, "dispatcher", 1)
	// The other way round: the directory has a's record only.
	d := rosterdir.Dir{Path: h.path("roster")}
	if err := d.DeletePrefix("conflict."); err != nil {
		t.Fatal(err)
	}
	putRecord(t, h, rosterdir.NodeKey("h"), newer)
	pullRecords(t, h, root, good)
	wantClaim(t, h, root, "dispatcher", 1)
}

// What a pull before these checks stored must not keep a good record out.
func TestAStoredRecordThatDoesNotCountBlocksNothing(t *testing.T) {
	h, root := claimScope(t)
	bad := signClaim(t, h, "a.key", "h", "dispatcher", 9)
	bad.rec.Signature.Algorithm = 0
	putRecord(t, h, bad.key, bad.rec)
	pullRecords(t, h, root, signClaim(t, h, "a.key", "h", "dispatcher", 2).rec)
	wantClaim(t, h, root, "dispatcher", 2)
}

// Claims go by node id, so a new device under an old id takes the claim over.
func TestApproveNamesAnInheritedClaim(t *testing.T) {
	h, root := claimScope(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	putClaim(t, h, "a.key", "dispatcher", 1)
	h.must("", "roster", "revoke", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--signer-key", h.path("admin.key"), "--node", "h")
	if _, err := h.pair(root, "h", "y"); err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(h.approved, "h has scheduler dispatcher, epoch 1 from an earlier claim") {
		t.Fatalf("not named:\n%s", h.approved)
	}
}
