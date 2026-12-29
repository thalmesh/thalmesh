package scenarios

import (
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// A duplicate send is acted on once, at both ends. The host client sends the same message twice with one
// idempotency key: the agent answers both with the same envelope id and files it once. Then the stored envelope is
// published into MAIL again under a fresh Nats-Msg-Id, as a resend after the hub's duplicate window: B's agent pulls
// the copy, and its INBOX dedup keeps it from reaching B's local client a second time.
func TestDuplicateSendIsActedOnOnce(t *testing.T) {
	b := testbed.Start(t)
	a, nb := b.Nodes[testbed.NodeA], b.Nodes[testbed.NodeB]
	h1 := b.Hubs[testbed.HubOne]
	mailboxB := nb.Member.Mailbox

	recv, err := b.StartRecv(nb, "host-it", 1, 40*time.Second)
	if err != nil {
		t.Fatal(err)
	}
	first := mustSend(t, b, a, mailboxB, "only once", "it-dup-1")
	second := mustSend(t, b, a, mailboxB, "only once", "it-dup-1")
	if second.EnvelopeID != first.EnvelopeID || second.Seq != first.Seq {
		t.Fatalf("a repeated send must get the first send's result: first %+v, second %+v", first, second)
	}
	got, err := recv.Wait(60 * time.Second)
	if err != nil {
		t.Fatal(err)
	}
	expectOne(t, got, testbed.NodeA, first.EnvelopeID, "only once")
	waitPhase(t, b, a, first.EnvelopeID, acked, 20*time.Second)

	if err := b.Republish(h1, mailboxB, first.EnvelopeID); err != nil {
		t.Fatal(err)
	}
	if n, err := b.MailMessages(h1, mailboxB); err != nil || n != 2 {
		t.Fatalf("the copy must be stored in MAIL next to the original: want 2, got %d (%v)", n, err)
	}
	expectNothing(t, b, nb, 8*time.Second)
	if !testbed.Eventually(10*time.Second, func() bool { return pending(b, h1, mailboxB) == 0 }) {
		t.Fatalf("B's agent did not take the copy from its mailbox (pending %d)", pending(b, h1, mailboxB))
	}
}

func pending(b *testbed.Bed, h *testbed.Hub, mailbox string) int {
	n, err := b.ConsumerPending(h, mailbox)
	if err != nil {
		return -1
	}
	return n
}
