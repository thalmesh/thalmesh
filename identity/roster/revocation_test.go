package roster

import (
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// Only a revocation's own content (V2-V4) and its signer (V1) decide whether
// it counts.

// permFx: key k is revoked, no node record carries it, and a second
// root-signed admin exists.
func permFx(t *testing.T, revoker func(f *fx) idkey.Signer) (*fx, *idkey.PrivateKey, *idkey.PrivateKey) {
	f := newFx(t)
	k, _ := idkey.GenerateKey()
	second, _ := idkey.GenerateKey()
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, f.adminRec(second))
	id := k.PublicKey().KeyID()
	f.add(revoker(f), thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: tScope, KeyId: id[:], NodeId: "node-c", Mailbox: "mailboxccccccccccccc", NatsUser: natsUser('C'),
		Reason: thalmeshv1.RevocationReason_REVOCATION_REASON_LOST,
	})
	return f, k, second
}

func wantRevoked(t *testing.T, f *fx, k *idkey.PrivateKey) {
	t.Helper()
	r, rules := f.load()
	if !r.IsRevoked(k.PublicKey().KeyID()) {
		t.Errorf("the key must be revoked; rejected records by index: %v", rules)
	}
	if n, ok := r.ByKeyID(k.PublicKey().KeyID()); ok {
		t.Errorf("the revoked key must not be a valid node: %s", n.Record.GetNodeId())
	}
}

func byAdmin(f *fx) idkey.Signer { return f.admin }
func byRoot(f *fx) idkey.Signer  { return f.root }

func TestARevocationNeedsNoNodeRecord(t *testing.T) {
	f, k, _ := permFx(t, byAdmin)
	wantRevoked(t, f, k)
}

func TestRevocationAndNodeRecordOfOneKey(t *testing.T) {
	f, k, second := permFx(t, byAdmin)
	f.add(second, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-c", k, "mailboxddddddddddddd", 5))
	wantRevoked(t, f, k)
}

func TestRootRevocationAndNodeRecordOfOneKey(t *testing.T) {
	f, k, second := permFx(t, byRoot)
	f.add(second, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-c", k, "mailboxddddddddddddd", 5))
	wantRevoked(t, f, k)
}

func TestRevocationAndNodeRecordOfARevokedAdmin(t *testing.T) {
	f, k, second := permFx(t, byAdmin)
	f.add(second, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-c", k, "mailboxddddddddddddd", 5))
	f.revoke(f.root, second, "")
	wantRevoked(t, f, k)
}

func TestRevokedAdminAndNodeRecordOfItsKey(t *testing.T) {
	f := newFx(t)
	second, _ := idkey.GenerateKey()
	rec := f.adminRec(second)
	rec.NatsUser = natsUser('E')
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, rec)
	id := second.PublicKey().KeyID()
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: tScope, KeyId: id[:], NatsUser: natsUser('E'), Reason: thalmeshv1.RevocationReason_REVOCATION_REASON_COMPROMISED,
	})
	if r, _ := f.load(); r.IsAdmin(id) {
		t.Fatal("the root revocation does not count")
	}
	f.add(second, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-e", second, "mailboxfffffffffffff", 5))
	if r, rules := f.load(); r.IsAdmin(id) {
		t.Errorf("the admin must be revoked; rejected: %v", rules)
	}
}
