package scenarios

import (
	"fmt"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// A revoked node is cut off and its mail is not delivered. Node B's agent is down while node A sends it a note,
// so the note waits in the hub's MAIL. Then B's revocation is put on the first hub only. That hub re-renders its config
// without B's user, reloads, closes B's live leaf link, deletes B's consumer and purges its mail; the second hub does
// the same once the hub-to-hub roster copy brings it the record. B's node server finds no hub any more, A's agent drops
// the queued envelope and refuses new sends to B, and B's restarted agent delivers nothing to B's local client.
// notInRoster is the agent's reject reason for a mailbox that is not in the verified roster (Recipient.NotInRoster).
const notInRoster = "destination not in the verified roster"

func TestRevokedNodeIsCutOffAndItsMailIsNotDelivered(t *testing.T) {
	b := testbed.Start(t)
	a, nb := b.Nodes[testbed.NodeA], b.Nodes[testbed.NodeB]
	h1, h2 := b.Hubs[testbed.HubOne], b.Hubs[testbed.HubTwo]
	mailboxB := nb.Member.Mailbox

	nb.Agent.Stop()
	out := mustSend(t, b, a, mailboxB, "before the revocation", "it-revoke-1")
	waitPhase(t, b, a, out.EnvelopeID, "ENVELOPE_PHASE_PUBLISHED", 20*time.Second)
	if n, err := b.MailMessages(h1, mailboxB); err != nil || n != 1 {
		t.Fatalf("before the revocation: want 1 message for B in MAIL, got %d (%v)", n, err)
	}
	if hub := b.LeafHub(nb); hub != h1.ID {
		t.Fatalf("before the revocation: B's leaf must be on %s, is on %q", h1.ID, hub)
	}

	if err := b.Revoke(h1, testbed.NodeB); err != nil {
		t.Fatal(err)
	}
	expectCutOff(t, b, nb, h1, h2)
	nb.Server.Stop()
	if err := b.StartNodeServerOnly(nb); err != nil {
		t.Fatal(err)
	}
	if !testbed.Consistently(8*time.Second, func() bool { return b.LeafHub(nb) == "" }) {
		t.Errorf("B's restarted server got a new leaf link to %q with its revoked nkey", b.LeafHub(nb))
	}
	waitPhase(t, b, a, out.EnvelopeID, "ENVELOPE_PHASE_DROPPED", 15*time.Second)

	again, err := b.Send(a, mailboxB, "after the revocation", "it-revoke-2")
	if err != nil {
		t.Fatal(err)
	}
	// A send to a destination outside the verified roster fails at once with a clear reason; it is never accepted and
	// then silently not delivered (contracts 2.2).
	if again.State != "SEND_STATE_REJECTED" || again.Reason != notInRoster || again.EnvelopeID != "" {
		t.Fatalf("a send to a revoked node must be REJECTED with %q and no envelope, got %+v", notInRoster, again)
	}

	if err := b.StartAgent(nb); err != nil {
		t.Fatal(err)
	}
	expectNothing(t, b, nb, 10*time.Second)
}

// expectCutOff checks the revoked node on both hubs: its live leaf link is closed and its mailbox is gone, first on the
// hub that got the record, then on the one that copies it (hubs copy each other's roster every minute).
func expectCutOff(t *testing.T, b *testbed.Bed, n *testbed.Node, first, second *testbed.Hub) {
	t.Helper()
	// nats-server leaves a removed user's live leaf link open over a reload, so the hub service has to close it.
	if !testbed.Eventually(10*time.Second, func() bool { return b.LeafHub(n) != first.ID }) {
		t.Errorf("%s's live leaf link to %s was not closed after the revocation", n.ID, first.ID)
	}
	expectMailboxGone(t, b, first, n.Member.Mailbox, 15*time.Second)
	expectMailboxGone(t, b, second, n.Member.Mailbox, 90*time.Second)
	if !testbed.Eventually(15*time.Second, func() bool { return b.LeafHub(n) == "" }) {
		t.Errorf("%s's leaf link to %q was not closed after both hubs had the revocation", n.ID, b.LeafHub(n))
	}
}

// expectMailboxGone waits until a hub has neither the mailbox's consumer nor any mail for it.
func expectMailboxGone(t *testing.T, b *testbed.Bed, h *testbed.Hub, mailbox string, within time.Duration) {
	t.Helper()
	var state string
	ok := testbed.Eventually(within, func() bool {
		has, err := b.HasConsumer(h, mailbox)
		n, merr := b.MailMessages(h, mailbox)
		state = fmt.Sprintf("consumer %v (%v), %d messages (%v)", has, err, n, merr)
		return err == nil && merr == nil && !has && n == 0
	})
	if !ok {
		t.Fatalf("%s: the revoked mailbox must be gone within %s: %s", h.ID, within, state)
	}
}

// expectNothing runs node's host client for a while and fails if any Body reaches it.
func expectNothing(t *testing.T, b *testbed.Bed, n *testbed.Node, within time.Duration) {
	t.Helper()
	recv, err := b.StartRecv(n, "host-it", 0, within)
	if err != nil {
		t.Fatal(err)
	}
	got, err := recv.Wait(within + 15*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	if len(got) != 0 {
		t.Fatalf("%s's local client must receive nothing, got %+v", n.ID, got)
	}
}
