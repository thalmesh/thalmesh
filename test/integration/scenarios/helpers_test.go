package scenarios

import (
	"fmt"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

const (
	queued = "SEND_STATE_QUEUED"
	acked  = "ENVELOPE_PHASE_ACKED"
)

// mustSend sends a note and fails the test unless the agent queued it.
func mustSend(t *testing.T, b *testbed.Bed, from *testbed.Node, mailbox, text, idem string) testbed.SendOut {
	t.Helper()
	out, err := b.Send(from, mailbox, text, idem)
	if err != nil {
		t.Fatal(err)
	}
	if out.State != queued || out.Error != "" || out.EnvelopeID == "" {
		t.Fatalf("send %q from %s: want QUEUED with an envelope id, got %+v", text, from.ID, out)
	}
	return out
}

// waitPhase waits until the sender's agent reports phase for the envelope, through the host client's Bus.
func waitPhase(t *testing.T, b *testbed.Bed, n *testbed.Node, id, phase string, within time.Duration) {
	t.Helper()
	var last testbed.StateOut
	ok := testbed.Eventually(within, func() bool {
		s, err := b.State(n, id)
		last = s
		return err == nil && s.Phase == phase
	})
	if !ok {
		t.Fatalf("envelope %s on %s: want %s within %s, last state %+v", id, n.ID, phase, within, last)
	}
}

// expectOne checks that exactly one Body arrived and that it is the one sent.
func expectOne(t *testing.T, got []testbed.Delivery, from, id, text string) {
	t.Helper()
	if len(got) != 1 {
		t.Fatalf("want exactly one delivery, got %d: %+v", len(got), got)
	}
	want := testbed.Delivery{Node: from, EnvelopeID: id, Kind: "assistant.note", Text: text}
	if got[0] != want {
		t.Fatalf("delivery: want %+v, got %+v", want, got[0])
	}
}

// deliverAB sends one note from node A's host client to node B's and checks it end to end: B's client gets it
// exactly once and A's agent reports the e2e ack. It returns the envelope id.
func deliverAB(t *testing.T, b *testbed.Bed, text, durable string) string {
	t.Helper()
	a, nb := b.Nodes[testbed.NodeA], b.Nodes[testbed.NodeB]
	recv, err := b.StartRecv(nb, durable, 1, 40*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	out := mustSend(t, b, a, nb.Member.Mailbox, text, fmt.Sprintf("it-%s-%d", durable, time.Now().UnixNano()))
	got, err := recv.Wait(60 * time.Second)
	if err != nil {
		t.Fatal(err)
	}
	expectOne(t, got, testbed.NodeA, out.EnvelopeID, text)
	waitPhase(t, b, a, out.EnvelopeID, acked, 20*time.Second)
	return out.EnvelopeID
}
