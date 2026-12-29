package scenarios

import (
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// An app on WebSocket receives its mailbox and acks. Node A's local client sends a note to the app's mailbox; the
// app client (its NatsMailboxTransport over WebSocket to the hub, its receiver and codec) pulls it, opens it, and
// sends the end-to-end ack sealed back to A, so A's agent reports ACKED.
func TestAppOnWebSocketReceivesItsMailboxAndAcks(t *testing.T) {
	b := testbed.Start(t)
	a := b.Nodes[testbed.NodeA]
	app, err := b.StartApp(1, 45*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	out := mustSend(t, b, a, b.App.Mailbox, "to the app", "it-app-1")
	got, err := app.Wait(70 * time.Second)
	if err != nil {
		t.Fatal(err)
	}
	expectOne(t, got, testbed.NodeA, out.EnvelopeID, "to the app")
	waitPhase(t, b, a, out.EnvelopeID, acked, 20*time.Second)
	if n, err := b.ConsumerPending(b.Hubs[testbed.HubOne], b.App.Mailbox); err != nil || n != 0 {
		t.Fatalf("the app must have acked its mailbox message on the hub: pending %d (%v)", n, err)
	}
}
