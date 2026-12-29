package scenarios

import (
	"testing"

	"github.com/thalmesh/thalmesh/test/integration/testbed"
)

// A note from node A's local client reaches node B's local client, acked end to end: host client Bus -> A's agent
// (seal with the identity library, OUTBOX) -> A's leaf -> hub MAIL -> B's agent (pull, open, INBOX, LOCAL_IN, e2e
// ack) -> B's host client Bus; the ack travels back and A's agent reports ACKED.
func TestNoteFromAReachesBAckedEndToEnd(t *testing.T) {
	b := testbed.Start(t)
	id := deliverAB(t, b, "first note", testbed.HostDurable)
	held, err := b.MailHolds(b.Hubs[testbed.HubOne], b.Nodes[testbed.NodeB].Member.Mailbox, id)
	if err != nil {
		t.Fatal(err)
	}
	if !held {
		t.Fatalf("the envelope %s did not travel through the preferred hub's MAIL", id)
	}
	view, err := b.AgentView(b.Nodes[testbed.NodeA])
	if err != nil {
		t.Fatal(err)
	}
	if len(view.Scopes) != 1 || !view.Scopes[0].LeafUp || view.Scopes[0].Hub != testbed.HubOne {
		t.Errorf("A's agent status: %+v, want its leaf up on the preferred hub", view.Scopes)
	}
	mailboxes := map[string]string{}
	for _, n := range view.Nodes {
		mailboxes[n.Node] = n.Mailbox
	}
	if want := b.Nodes[testbed.NodeB].Member.Mailbox; mailboxes[testbed.NodeB] != want {
		t.Errorf("A's agent has mailbox %q for node B, want %q", mailboxes[testbed.NodeB], want)
	}
}
