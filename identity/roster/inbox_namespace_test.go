package roster

import (
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// A node whose mailbox equals a peer hub's node id would read the hub's API
// replies (hub peer users get _INBOX_<hub node id>.>, nodes
// _INBOX_<mailbox>.>): mailboxes, admin key ids and peer hubs' node ids are
// one N4 namespace.
func TestMailboxEqualToPeerHubNodeIDIsN4(t *testing.T) {
	f := newFx(t)
	f.records = f.records[:2]
	f.records[0], _ = Sign(f.root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, f.scope(1, "hubalphahubz"))
	hub := f.node("hubalphahubz", f.a, "mailboxaaaaaaaaaaaaa", 1, "hub")
	hub.PeerNatsUser = natsUser('P')
	f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, hub)
	f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-b", f.b, "hubalphahubz", 1))
	r, rej := Load(RootKey{Scope: tScope, PublicKey: f.root.PublicKey()}, f.records, now)
	for _, x := range rej {
		t.Logf("rejected %d %s %s", x.Index, x.Rule, x.Reason)
	}
	if _, ok := r.Node("node-b"); ok {
		if _, ok := r.Node("hubalphahubz"); ok {
			t.Fatal("node-b (mailbox = hub node id) and the hub are both valid: node-b may subscribe _INBOX_hubalphahubz.>")
		}
	}
}

// A root revocation the revocation pass rejects (V4) does not exempt the
// admin from NATS-user uniqueness: two valid admins never share one user.
func TestRootRevocationFailingV4DoesNotExemptAdmin(t *testing.T) {
	f := newFx(t)
	t2, _ := idkey.GenerateKey()
	u := natsUser('Q')
	a1 := f.adminRec(f.admin)
	a1.NatsUser = u
	f.records[1], _ = Sign(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, a1)
	a2 := f.adminRec(t2)
	a2.NatsUser = u
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, a2)
	// t2 signs a NodeRecord carrying its own key id (any admin may).
	n := f.node("node-t", t2, "mailboxtttttttttttt", 1)
	f.add(t2, thalmeshv1.RecordType_RECORD_TYPE_NODE, n)
	id := t2.PublicKey().KeyID()
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: tScope, KeyId: id[:], NatsUser: u, // names the admin's NATS user, not the node's
	})
	r, rej := Load(RootKey{Scope: tScope, PublicKey: f.root.PublicKey()}, f.records, now)
	for _, x := range rej {
		t.Logf("rejected %d %s %s", x.Index, x.Rule, x.Reason)
	}
	if r.IsAdmin(id) && r.IsAdmin(f.admin.PublicKey().KeyID()) {
		t.Fatal("two valid admins share one NATS user (V4-rejected root revocation still exempts from A2)")
	}
}
