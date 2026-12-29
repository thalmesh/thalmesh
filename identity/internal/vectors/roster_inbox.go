package vectors

import (
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
)

// inboxNamespace: node mailboxes, admin key ids in hex and the node ids of
// hubs with a peer user are one N4 namespace (each names an _INBOX_<x>.>
// prefix). A node whose mailbox is a peer hub's node id takes both out; a
// peer hub whose node id is admin-1's key id hex is out, the admin stays; a
// hub without a peer user may carry an admin's key id as its node id.
func inboxNamespace() *recs {
	admin := Key("admin-1")
	r := base()
	r.add(adminRecord(Key("root"), Key("admin-2")))
	hub := func(id, peer, user string) *thalmeshv1.SignedRecord {
		n := node(id, Now, "hub")
		n.PeerNatsUser, n.NatsUser = peer, user
		return sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, n)
	}
	r.bad("N4", hub("peerhubwwwww", "U"+strings.Repeat("V", 55), "U"+strings.Repeat("W", 55)))
	reader := node("node-j", Now)
	reader.Mailbox = "peerhubwwwww"
	r.bad("N4", sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, reader))
	r.bad("N4", hub(keyIDHex("admin-1"), "U"+strings.Repeat("R", 55), "U"+strings.Repeat("S", 55)))
	r.add(hub(keyIDHex("admin-2"), "", "U"+strings.Repeat("T", 55)))
	return r
}
