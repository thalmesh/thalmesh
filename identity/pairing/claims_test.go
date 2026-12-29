package pairing

import (
	"errors"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// From the review probe TestProbePeerUserClaimEvictsHub: a device whose
// NATS user copies a hub's peer user, or an admin's NATS user, is refused;
// otherwise N4 would evict the hub.
func TestCopiedPeerOrAdminUserRefused(t *testing.T) {
	s := &scopeKeys{}
	s.root, _ = idkey.GenerateKey()
	s.admin, _ = idkey.GenerateKey()
	aid := s.admin.PublicKey().KeyID()
	adminUser := "U" + strings.Repeat("M", 55)
	s.sign(t, s.root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
		Scope: scope, RootPublicKey: s.root.PublicKey().Bytes(), Hubs: []string{"hub-a"}, Version: 1})
	s.sign(t, s.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
		Scope: scope, AdminPublicKey: s.admin.PublicKey().Bytes(), KeyId: aid[:], NatsUser: adminUser})
	hub, _ := idkey.GenerateKey()
	hid := hub.PublicKey().KeyID()
	peer := "U" + strings.Repeat("P", 55)
	s.sign(t, s.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
		Scope: scope, NodeId: "hub-a", Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: hub.PublicKey().Bytes(), KeyId: hid[:], Mailbox: "hubmailboxaaaaaaaaaa",
		NatsUser: "U" + strings.Repeat("H", 55), PeerNatsUser: peer, RolesAllowed: []string{"hub"},
		HubLeafUrls: []string{"tls://hub-a.invalid:7422"}})
	r := s.roster(t)
	if _, ok := r.Node("hub-a"); !ok {
		t.Fatal("setup: hub-a invalid")
	}
	for name, user := range map[string]string{"hub's peer user": peer, "admin's NATS user": adminUser} {
		q := newRequest(t, "node-x")
		q.NatsUser = user
		if _, err := CheckRequest(r, q, false); !errors.Is(err, ErrClaimTaken) {
			t.Errorf("request copying the %s: %v", name, err)
		}
	}
}
