package scenarios

import (
	"os"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// holder reads the hub-role lease from a hub, or nil.
func holder(b *testbed.Bed, h *testbed.Hub) *thalmeshv1.LeaseRecord {
	l, err := b.HubLease(h)
	if err != nil {
		return nil
	}
	return l
}

// The preferred hub takes the hub role at epoch 1, its agent signs the lease, both hubs hold it, and the holder
// renews it at the next look (every minute): the same holder and epoch, a later renewal time.
func TestHubLeaseIsHeldAndRenewed(t *testing.T) {
	b := testbed.StartWith(t, testbed.Options{HubAgents: true})
	h1, h2 := b.Hubs[testbed.HubOne], b.Hubs[testbed.HubTwo]
	var first *thalmeshv1.LeaseRecord
	if !testbed.Eventually(150*time.Second, func() bool {
		first = holder(b, h1)
		l2 := holder(b, h2)
		return first != nil && l2 != nil && l2.GetEpoch() == first.GetEpoch()
	}) {
		t.Fatalf("no hub-role lease on both hubs within 150 s: h1 %v, h2 %v\n%s", holder(b, h1), holder(b, h2), b.Hubs[testbed.HubOne].Service.Tail(3000))
	}
	if first.GetHolderNode() != testbed.HubOne || first.GetEpoch() != 1 {
		t.Fatalf("the preferred hub must hold the role at epoch 1, got %v", first)
	}
	var later *thalmeshv1.LeaseRecord
	if !testbed.Eventually(150*time.Second, func() bool {
		later = holder(b, h1)
		return later != nil && later.GetRenewedAtUnixMs() > first.GetRenewedAtUnixMs()
	}) {
		t.Fatalf("the holder did not renew its lease within 150 s: %v", holder(b, h1))
	}
	if later.GetHolderNode() != testbed.HubOne || later.GetEpoch() != first.GetEpoch() {
		t.Fatalf("a renewal keeps holder and epoch: first %v, later %v", first, later)
	}
}

// The holder dies. The lease goes stale after ten minutes without a renewal, and the other hub takes the role with
// epoch + 1. It takes about twelve minutes, so it runs only with IT_LONG=1.
func TestHubLeaseExpiresAndTheOtherHubTakesOver(t *testing.T) {
	if os.Getenv("IT_LONG") != "1" {
		t.Skip("takes about twelve minutes; set IT_LONG=1")
	}
	b := testbed.StartWith(t, testbed.Options{HubAgents: true})
	h1, h2 := b.Hubs[testbed.HubOne], b.Hubs[testbed.HubTwo]
	if !testbed.Eventually(150*time.Second, func() bool {
		l := holder(b, h2)
		return l != nil && l.GetHolderNode() == testbed.HubOne
	}) {
		t.Fatal("the preferred hub did not take the role")
	}
	b.CrashHostOf(h1)
	crashed := time.Now()
	var l *thalmeshv1.LeaseRecord
	// Ten minutes of lease plus a margin, and never past go test's own deadline: a timeout panic skips t.Cleanup, so
	// the testbed would not stop its processes.
	wait := 12 * time.Minute
	if dl, ok := t.Deadline(); ok && time.Until(dl)-time.Minute < wait {
		wait = time.Until(dl) - time.Minute
	}
	if !testbed.Eventually(wait, func() bool {
		l = holder(b, h2)
		return l != nil && l.GetHolderNode() == testbed.HubTwo
	}) {
		t.Fatalf("the other hub did not take the role within %s of the crash: %v", wait.Round(time.Second), holder(b, h2))
	}
	if since := time.Since(crashed); since < 9*time.Minute {
		t.Errorf("the role moved after %s: a lease must stay valid for ten minutes without renewal", since)
	}
	if l.GetEpoch() != 2 {
		t.Errorf("a takeover raises the epoch by one: got %d", l.GetEpoch())
	}
}
