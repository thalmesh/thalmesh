package scenarios

import (
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// A node sends to its own mailbox: the note goes up A's leaf into the hub's MAIL like any other, comes back down to A's
// agent, is opened with A's own epoch key, and reaches A's local client exactly once, acked end to end.
func TestNodeSendsToItsOwnMailbox(t *testing.T) {
	b := testbed.Start(t)
	a := b.Nodes[testbed.NodeA]
	recv, err := b.StartRecv(a, testbed.HostDurable, 1, 40*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	out := mustSend(t, b, a, a.Member.Mailbox, "a note to myself", "it-self-1")
	got, err := recv.Wait(60 * time.Second)
	if err != nil {
		t.Fatal(err)
	}
	expectOne(t, got, testbed.NodeA, out.EnvelopeID, "a note to myself")
	waitPhase(t, b, a, out.EnvelopeID, acked, 20*time.Second)
	held, err := b.MailHolds(b.Hubs[testbed.HubOne], a.Member.Mailbox, out.EnvelopeID)
	if err != nil {
		t.Fatal(err)
	}
	if !held {
		t.Fatalf("the envelope %s did not travel through the preferred hub's MAIL", out.EnvelopeID)
	}
}
