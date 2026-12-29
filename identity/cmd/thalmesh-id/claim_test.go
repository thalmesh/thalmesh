package main

import (
	"math"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// claimScope is setup's scope with admins a, b and c and node h, which c
// enrolled.
func claimScope(t *testing.T) (*harness, string) {
	h, root := setup(t)
	for _, k := range []string{"a.key", "b.key", "c.key"} {
		addAdmin(t, h, k)
	}
	n, _ := signNode(t, h, "c.key", "h", 1, "h")
	putRecord(t, h, rosterdir.NodeKey("h"), n)
	return h, root
}

func claimAs(h *harness, root, admin string, extra ...string) (string, error) {
	return h.run("", append([]string{"roster", "claim", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--admin-key", h.path(admin), "--host", "h", "--offline-i-know"}, extra...)...)
}

func mustClaim(t *testing.T, h *harness, root, admin string, extra ...string) string {
	t.Helper()
	out, err := claimAs(h, root, admin, extra...)
	if err != nil {
		t.Fatal(err)
	}
	return out
}

func signClaim(t *testing.T, h *harness, admin, host, role string, epoch uint64) write {
	t.Helper()
	k, err := idkey.LoadIdentityKey(h.path(admin))
	if err != nil {
		t.Fatal(err)
	}
	w, err := claimWrite(k, "scope-a", roster.HostClaim{HostNode: host, SchedulerRole: role, Epoch: epoch}, 1)
	if err != nil {
		t.Fatal(err)
	}
	return w
}

func putClaim(t *testing.T, h *harness, admin, role string, epoch uint64) {
	t.Helper()
	w := signClaim(t, h, admin, "h", role, epoch)
	putRecord(t, h, w.key, w.rec)
}

func wantClaim(t *testing.T, h *harness, root, role string, epoch uint64) {
	t.Helper()
	got, ok := loadDir(t, h, root).Claim("h")
	if want := (roster.HostClaim{HostNode: "h", SchedulerRole: role, Epoch: epoch}); !ok || got != want {
		t.Fatalf("claim of h is %+v (%v), want %+v", got, ok, want)
	}
}

func TestClaimRaisesTheEpochAndShows(t *testing.T) {
	h, root := claimScope(t)
	if out := mustClaim(t, h, root, "a.key", "--no-scheduler"); !strings.Contains(out, "nothing to write") {
		t.Fatalf("releasing a host nobody claimed wrote something:\n%s", out)
	}
	if out := mustClaim(t, h, root, "a.key", "--scheduler", "dispatcher"); !strings.Contains(out, "no valid node may hold role dispatcher") {
		t.Fatalf("no note about a role nobody may hold:\n%s", out)
	}
	wantClaim(t, h, root, "dispatcher", 1)
	if out := mustClaim(t, h, root, "b.key", "--scheduler", "dispatcher"); !strings.Contains(out, "nothing to write") {
		t.Fatalf("the same claim was written again:\n%s", out)
	}
	mustClaim(t, h, root, "b.key", "--scheduler", "other")
	wantClaim(t, h, root, "other", 2)
	mustClaim(t, h, root, "a.key", "--no-scheduler")
	wantClaim(t, h, root, "", 3)
	out := h.must("", "roster", "show", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root)
	if !strings.Contains(out, "claim h no scheduler, epoch 3\n") || !strings.Contains(out, "rule C4, superseded by epoch 3") {
		t.Fatalf("show does not list the claims:\n%s", out)
	}
}

func TestAClaimEndsAConflict(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "dispatcher", 4)
	putClaim(t, h, "b.key", "other", 4)
	out := h.must("", "roster", "show", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root)
	if !strings.Contains(out, "claim h a conflict at epoch 4 (follows nobody)") {
		t.Fatalf("show hides the conflict:\n%s", out)
	}
	mustClaim(t, h, root, "a.key", "--no-scheduler")
	wantClaim(t, h, root, "", 5)
}

func TestClaimRefusals(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "b.key", "other", math.MaxUint64)
	h.must("", "keygen", "--out", h.path("stranger.key"))
	for _, c := range []struct {
		admin, want string
		args        []string
	}{
		{"a.key", "exactly one of --scheduler and --no-scheduler", nil},
		{"a.key", "exactly one of --scheduler and --no-scheduler", []string{"--scheduler", "x", "--no-scheduler"}},
		{"a.key", "bad --scheduler", []string{"--scheduler", "Not A Role"}},
		{"a.key", "not a valid node", []string{"--scheduler", "x", "--host", "nobody"}},
		{"a.key", "cannot be exceeded", []string{"--scheduler", "x"}},
		{"stranger.key", "not a valid admin", []string{"--scheduler", "x"}},
		{"root.key", "not a valid admin", []string{"--scheduler", "x"}},
	} {
		if _, err := claimAs(h, root, c.admin, c.args...); err == nil || !strings.Contains(err.Error(), c.want) {
			t.Errorf("%s %v: %v, want %q", c.admin, c.args, err, c.want)
		}
	}
	if _, err := h.run("", "roster", "claim", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root,
		"--admin-key", h.path("a.key"), "--host", "h", "--scheduler", "x"); err == nil || !strings.Contains(err.Error(), "--offline-i-know") {
		t.Errorf("a claim without the hubs' rosters is not refused: %v", err)
	}
}

// Only the hub knows the higher claim: the pull brings it in, so the new one
// goes above it.
func TestClaimPullsTheHubsFirst(t *testing.T) {
	h, root := claimScope(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	copyDir(t, h.path("roster"), h.path("a"))
	for _, w := range []write{signClaim(t, h, "b.key", "h", "other", math.MaxInt64+5), signClaim(t, h, "root.key", "h", "rogue", math.MaxInt64+9)} {
		if err := (rosterdir.Dir{Path: h.path("a")}).Put(w.key, w.rec); err != nil {
			t.Fatal(err)
		}
	}
	putClaim(t, h, "b.key", "other", 3) // the directory's older copy, under the same key
	h.hubs = fakeHubs{"hub-a": h.path("a")}
	mustClaim(t, h, root, "a.key", "--scheduler", "dispatcher")
	wantClaim(t, h, root, "dispatcher", math.MaxInt64+6)
	snap, _ := rosterdir.Dir{Path: h.path("roster")}.Snapshot()
	for _, k := range snap.Keys {
		if strings.HasSuffix(k, ".rogue") || strings.HasPrefix(k, "conflict.") {
			t.Errorf("the pull stored %s", k)
		}
	}
}

// The algorithm is outside the signature. A hub that changes it must not make
// the pull replace a good claim by one that evaluation refuses.
func TestPullRefusesAChangedAlgorithm(t *testing.T) {
	h, root := claimScope(t)
	putClaim(t, h, "a.key", "dispatcher", 1)
	rk, _ := rootKey("scope-a", root)
	good := signClaim(t, h, "a.key", "h", "dispatcher", 2)
	bad := proto.Clone(good.rec).(*thalmeshv1.SignedRecord)
	bad.Signature.Algorithm = 0
	for _, c := range []struct {
		rec   *thalmeshv1.SignedRecord
		epoch uint64
	}{{bad, 1}, {good.rec, 2}} {
		m, err := newMerger(rosterdir.Dir{Path: h.path("roster")}, rk)
		if err != nil {
			t.Fatal(err)
		}
		if err := m.page([]*thalmeshv1.SignedRecord{c.rec}); err != nil {
			t.Fatal(err)
		}
		if err := m.finish(); err != nil {
			t.Fatal(err)
		}
		wantClaim(t, h, root, "dispatcher", c.epoch)
	}
}
