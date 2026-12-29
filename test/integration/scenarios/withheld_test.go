package scenarios

import (
	"os"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// The control of the revocation scenario: the same setup, but B's revocation is made and signed and then withheld from
// both hubs. Nothing may be cut off: for longer than the hubs' roster copy takes, B's mailbox keeps its consumer and
// its queued note on both hubs, and B's leaf link stays up. This shows that the cut-off checks of the revocation scenario
// can fail, so that its passing means something. With its start it takes about 160 seconds, so it runs only with IT_LONG=1.
func TestWithheldRevocationCutsNothingOff(t *testing.T) {
	if os.Getenv("IT_LONG") != "1" {
		t.Skip("takes about 160 seconds; set IT_LONG=1")
	}
	b := testbed.Start(t)
	a, nb := b.Nodes[testbed.NodeA], b.Nodes[testbed.NodeB]
	h1, h2 := b.Hubs[testbed.HubOne], b.Hubs[testbed.HubTwo]
	mailboxB := nb.Member.Mailbox

	nb.Agent.Stop()
	out := mustSend(t, b, a, mailboxB, "before the withheld revocation", "it-withheld-1")
	waitPhase(t, b, a, out.EnvelopeID, "ENVELOPE_PHASE_PUBLISHED", 20*time.Second)
	if _, err := b.Scope.Revocation(testbed.NodeB); err != nil {
		t.Fatal(err)
	}

	var problem string
	if !testbed.Consistently(90*time.Second, func() bool {
		problem = mailboxIntact(b, nb, mailboxB, h1, h2)
		return problem == ""
	}) {
		t.Fatalf("B was cut off although its revocation was never put on a hub: %s", problem)
	}
}

// mailboxIntact returns what is missing of B's mailbox and leaf link, or "" when all of it is there.
func mailboxIntact(b *testbed.Bed, node *testbed.Node, mailbox string, h1, h2 *testbed.Hub) string {
	if hub := b.LeafHub(node); hub != h1.ID {
		return "B's leaf link is on " + hub + ", not on " + h1.ID
	}
	for _, h := range []*testbed.Hub{h1, h2} {
		// Only a definite answer fails the control; an error (a slow connect) is logged and the check goes on.
		if has, err := b.HasConsumer(h, mailbox); err != nil {
			b.T.Logf("withheld control: consumer check on %s: %v", h.ID, err)
		} else if !has {
			return h.ID + " has no consumer for B's mailbox"
		}
	}
	if count, err := b.MailMessages(h1, mailbox); err != nil {
		b.T.Logf("withheld control: mail count on %s: %v", h1.ID, err)
	} else if count != 1 {
		return h1.ID + " does not hold B's queued note"
	}
	return ""
}
