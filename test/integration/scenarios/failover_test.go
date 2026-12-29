package scenarios

import (
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// The same path through hub failover and return home. The preferred hub crashes: both node servers' leaves move to
// the second hub, and a note goes through the second hub's MAIL, acked end to end. The preferred hub comes back with
// its store: the nodes return home (their agents' fail-back moves the leaves) and the next note goes through the
// preferred hub again.
func TestNoteThroughHubFailoverAndReturnHome(t *testing.T) {
	b := testbed.Start(t)
	h1, h2 := b.Hubs[testbed.HubOne], b.Hubs[testbed.HubTwo]
	mailboxB := b.Nodes[testbed.NodeB].Member.Mailbox
	deliverAB(t, b, "before the failover", "host-it")

	b.CrashHub(h1)
	waitLeaves(t, b, testbed.HubTwo, 30*time.Second)
	id := deliverAB(t, b, "during the failover", "host-it")
	expectHeld(t, b, h2, mailboxB, id)

	if err := b.StartHub(h1); err != nil {
		t.Fatal(err)
	}
	waitLeaves(t, b, testbed.HubOne, 60*time.Second)
	id = deliverAB(t, b, "after return home", "host-it")
	expectHeld(t, b, h1, mailboxB, id)
}

// waitLeaves waits until both node servers' leaves are connected to hub.
func waitLeaves(t *testing.T, b *testbed.Bed, hub string, within time.Duration) {
	t.Helper()
	for _, id := range []string{testbed.NodeA, testbed.NodeB} {
		n := b.Nodes[id]
		if !testbed.Eventually(within, func() bool { return b.LeafHub(n) == hub }) {
			t.Fatalf("%s: leaf not on %s within %s (now %q)", id, hub, within, b.LeafHub(n))
		}
	}
}

func expectHeld(t *testing.T, b *testbed.Bed, h *testbed.Hub, mailbox, id string) {
	t.Helper()
	held, err := b.MailHolds(h, mailbox, id)
	if err != nil {
		t.Fatal(err)
	}
	if !held {
		t.Fatalf("envelope %s did not travel through %s's MAIL", id, h.ID)
	}
}
