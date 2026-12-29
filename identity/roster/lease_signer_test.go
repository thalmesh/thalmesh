package roster

import (
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
)

func TestLeaseSigner(t *testing.T) {
	f := newFx(t)
	r, _ := f.load()
	s := NewLeaseSigner(f.a, tScope, "node-a", func() int64 { return 777 })
	sr, err := s.Sign(&thalmeshv1.LeaseRecord{Scope: tScope, Role: "hub", HolderNode: "node-a", Epoch: 4, RenewedAtUnixMs: 1}, r)
	if err != nil {
		t.Fatal(err)
	}
	l, err := r.VerifyLease(sr)
	if err != nil || l.GetEpoch() != 4 || l.GetRenewedAtUnixMs() != 777 || sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_LEASE {
		t.Fatalf("signed lease: %v %+v", err, l)
	}
	refusals := map[*thalmeshv1.LeaseRecord]error{
		{Scope: "scope-b", Role: "hub", HolderNode: "node-a"}:    ErrLeaseScope,
		{Scope: tScope, Role: "hub", HolderNode: "node-b"}:       ErrLeaseHolder,
		{Scope: tScope, Role: "assistant", HolderNode: "node-a"}: ErrLeaseRole,
	}
	for req, want := range refusals {
		if _, err := s.Sign(req, r); err != want {
			t.Errorf("%+v: got %v, want %v", req, err, want)
		}
	}
	// A signer whose key is not the node's, or a revoked node, signs nothing.
	if _, err := NewLeaseSigner(f.b, tScope, "node-a", s.now).Sign(&thalmeshv1.LeaseRecord{Scope: tScope, Role: "hub", HolderNode: "node-a"}, r); err != ErrLeaseSelf {
		t.Fatalf("other key: %v", err)
	}
	f.revoke(f.admin, f.a, "node-a")
	r, _ = f.load()
	if _, err := s.Sign(&thalmeshv1.LeaseRecord{Scope: tScope, Role: "hub", HolderNode: "node-a"}, r); err != ErrLeaseSelf {
		t.Fatalf("revoked node: %v", err)
	}
}

func TestLeaseSignerEpochAndClock(t *testing.T) {
	f := newFx(t)
	r, _ := f.load()
	clock := int64(1000)
	s := NewLeaseSigner(f.a, tScope, "node-a", func() int64 { return clock })
	req := &thalmeshv1.LeaseRecord{Scope: tScope, Role: "hub", HolderNode: "node-a", Epoch: 1}
	if _, err := s.Sign(&thalmeshv1.LeaseRecord{Scope: tScope, Role: "hub", HolderNode: "node-a"}, r); err != ErrLeaseEpoch {
		t.Fatalf("epoch 0: %v", err)
	}
	renewed := func() int64 {
		sr, err := s.Sign(req, r)
		if err != nil {
			t.Fatal(err)
		}
		l, _ := r.VerifyLease(sr)
		return l.GetRenewedAtUnixMs()
	}
	first := renewed()
	clock = 400 // the clock steps back
	if second := renewed(); second != first+1 {
		t.Fatalf("renewed_at %d after %d", second, first)
	}
	clock = 0
	if _, err := s.Sign(req, r); err != ErrLeaseClock {
		t.Fatalf("clock at 0: %v", err)
	}
}

// From the round-3 probe: renewed_at never runs more than SkewMs ahead of
// the clock. Signing at T+SkewMs and then with the clock back at T reaches
// the bound in two steps; the next one is refused.
func TestLeaseSignerStaysWithinSkew(t *testing.T) {
	f := newFx(t)
	r, _ := f.load()
	const base = int64(1_800_000_000_000)
	now := base + SkewMs
	s := NewLeaseSigner(f.a, tScope, "node-a", func() int64 { return now })
	req := &thalmeshv1.LeaseRecord{Scope: tScope, Role: "hub", HolderNode: "node-a", Epoch: 1}
	if _, err := s.Sign(req, r); err != nil {
		t.Fatal(err)
	}
	now = base // last is now exactly SkewMs ahead
	if _, err := s.Sign(req, r); err != ErrLeaseAhead {
		t.Fatalf("sign past the bound: %v", err)
	}
	now = base + 1
	sr, err := s.Sign(req, r)
	if err != nil {
		t.Fatal(err)
	}
	if l, _ := r.VerifyLease(sr); l.GetRenewedAtUnixMs() != base+SkewMs+1 {
		t.Fatalf("renewed_at %d", l.GetRenewedAtUnixMs())
	}
}
