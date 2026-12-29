package roster

import (
	"crypto/ecdh"
	"crypto/hpke"
	"slices"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

const (
	tScope = "scope-a"
	now    = int64(1_800_000_000_000)
)

type fx struct {
	t                 *testing.T
	root, admin, a, b *idkey.PrivateKey
	records           []*thalmeshv1.SignedRecord
}

func newFx(t *testing.T) *fx {
	f := &fx{t: t}
	for _, k := range []**idkey.PrivateKey{&f.root, &f.admin, &f.a, &f.b} {
		*k, _ = idkey.GenerateKey()
	}
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, f.scope(1, "node-a"))
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, f.adminRec(f.admin))
	f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-a", f.a, "mailboxaaaaaaaaaaaaa", 1, "hub"))
	f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-b", f.b, "mailboxbbbbbbbbbbbbb", 1))
	return f
}

func (f *fx) add(s idkey.Signer, t thalmeshv1.RecordType, m proto.Message) int {
	sr, err := Sign(s, t, m)
	if err != nil {
		f.t.Fatal(err)
	}
	f.records = append(f.records, sr)
	return len(f.records) - 1
}

func (f *fx) scope(version uint64, hubs ...string) *thalmeshv1.ScopeRecord {
	return &thalmeshv1.ScopeRecord{Scope: tScope, RootPublicKey: f.root.PublicKey().Bytes(), Hubs: hubs, Version: version}
}

func (f *fx) adminRec(k *idkey.PrivateKey) *thalmeshv1.AdminRecord {
	id := k.PublicKey().KeyID()
	return &thalmeshv1.AdminRecord{Scope: tScope, AdminPublicKey: k.PublicKey().Bytes(), KeyId: id[:], Label: "approver"}
}

func natsUser(c byte) string { return "U" + string(slices.Repeat([]byte{c}, 55)) }

func (f *fx) node(id string, k *idkey.PrivateKey, mailbox string, at int64, roles ...string) *thalmeshv1.NodeRecord {
	kid := k.PublicKey().KeyID()
	return &thalmeshv1.NodeRecord{
		Scope: tScope, NodeId: id, Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: k.PublicKey().Bytes(), KeyId: kid[:], Mailbox: mailbox,
		NatsUser: natsUser(mailbox[len(mailbox)-1] - 'a' + 'A'), RolesAllowed: roles, EnrolledAtUnixMs: at,
	}
}

func (f *fx) revoke(signer idkey.Signer, k *idkey.PrivateKey, node string) {
	id := k.PublicKey().KeyID()
	f.add(signer, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: tScope, KeyId: id[:], NodeId: node, Reason: thalmeshv1.RevocationReason_REVOCATION_REASON_LOST,
	})
}

func (f *fx) epoch(node string, k *idkey.PrivateKey, created int64) *thalmeshv1.EpochKeyRecord {
	priv, _ := hpke.DHKEM(ecdh.P256()).GenerateKey()
	pub := priv.PublicKey().Bytes()
	id := idkey.DeriveKeyID(idkey.EpochKeyIDContext, pub)
	return &thalmeshv1.EpochKeyRecord{Scope: tScope, NodeId: node, EpochKeyId: id[:], PublicKey: pub, CreatedAtUnixMs: created}
}

func (f *fx) load() (*Roster, map[int]string) {
	r, rej := Load(RootKey{Scope: tScope, PublicKey: f.root.PublicKey()}, f.records, now)
	rules := map[int]string{}
	for _, x := range rej {
		rules[x.Index] = x.Rule
	}
	return r, rules
}

func TestHappyPath(t *testing.T) {
	f := newFx(t)
	f.add(f.a, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, f.epoch("node-a", f.a, now-10))
	newer := f.epoch("node-a", f.a, now-5)
	f.add(f.a, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, newer)
	r, rej := f.load()
	if len(rej) != 0 {
		t.Fatalf("rejected: %v", rej)
	}
	if v, ok := r.ByKeyID(f.b.PublicKey().KeyID()); !ok || v.Record.GetNodeId() != "node-b" {
		t.Fatal("ByKeyID")
	}
	if hubs := r.Hubs(); len(hubs) != 1 || hubs[0].Record.GetNodeId() != "node-a" {
		t.Fatal("Hubs")
	}
	if h := r.HoldersAllowed("hub"); len(h) != 1 {
		t.Fatal("HoldersAllowed")
	}
	k, ok := r.CurrentEpochKey("node-a")
	if !ok || k.CreatedAtUnixMs != now-5 || !slices.Equal(k.PublicKey, newer.PublicKey) {
		t.Fatal("CurrentEpochKey is not the newest")
	}
}

func TestRejections(t *testing.T) {
	type tc struct {
		name string
		add  func(f *fx) int
		rule string
	}
	other, _ := idkey.GenerateKey()
	cases := []tc{
		{"scope not by root", func(f *fx) int {
			return f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, f.scope(2))
		}, "S1"},
		{"admin not by root", func(f *fx) int { return f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, f.adminRec(other)) }, "A1"},
		{"node not by admin", func(f *fx) int {
			return f.add(f.a, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-c", other, "mailboxccccccccccccc", 1))
		}, "N1"},
		{"node bad mailbox", func(f *fx) int {
			return f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-c", other, "Mailbox-c", 1))
		}, "N2"},
		{"other scope", func(f *fx) int {
			n := f.node("node-c", other, "mailboxccccccccccccc", 1)
			n.Scope = "scope-b"
			return f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, n)
		}, "R1"},
		{"epoch by another key", func(f *fx) int {
			return f.add(f.b, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, f.epoch("node-a", f.a, now))
		}, "E1"},
		{"epoch id mismatch", func(f *fx) int {
			e := f.epoch("node-a", f.a, now)
			e.EpochKeyId[0] ^= 1
			return f.add(f.a, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, e)
		}, "E2"},
		{"epoch from the future", func(f *fx) int {
			return f.add(f.a, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, f.epoch("node-a", f.a, now+SkewMs+1))
		}, "E3"},
		{"shared mailbox", func(f *fx) int {
			return f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-c", other, "mailboxaaaaaaaaaaaaa", 1))
		}, "N4"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			f := newFx(t)
			i := c.add(f)
			_, rules := f.load()
			if rules[i] != c.rule {
				t.Fatalf("record %d: rule %q, want %q (all: %v)", i, rules[i], c.rule, rules)
			}
		})
	}
}

func TestRevokedNodeAndEpochKeys(t *testing.T) {
	f := newFx(t)
	f.add(f.b, thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY, f.epoch("node-b", f.b, now))
	f.revoke(f.admin, f.b, "node-b")
	r, rules := f.load()
	if _, ok := r.Node("node-b"); ok || !r.IsRevoked(f.b.PublicKey().KeyID()) {
		t.Fatal("revoked node still valid")
	}
	if _, ok := r.CurrentEpochKey("node-b"); ok {
		t.Fatal("revoked node's epoch key still current")
	}
	if rules[3] != "N3" || rules[4] != "E1" {
		t.Fatalf("rules: %v", rules)
	}
	// Re-enrolling the revoked key under a new node id stays refused.
	i := f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-b2", f.b, "mailboxddddddddddddd", 9))
	if _, rules = f.load(); rules[i] != "N3" {
		t.Fatalf("re-enrolment: %v", rules)
	}
}

func TestRevokedAdminInvalidatesItsNodes(t *testing.T) {
	f := newFx(t)
	f.revoke(f.root, f.admin, "")
	r, rules := f.load()
	if r.IsAdmin(f.admin.PublicKey().KeyID()) || len(r.Nodes()) != 0 {
		t.Fatal("revoked admin's nodes still valid")
	}
	if rules[1] != "A3" || rules[2] != "N1" || rules[3] != "N1" {
		t.Fatalf("rules: %v", rules)
	}
	// The revoke tool re-signs the survivors with another admin.
	admin2, _ := idkey.GenerateKey()
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, f.adminRec(admin2))
	f.add(admin2, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-a", f.a, "mailboxaaaaaaaaaaaaa", 2, "hub"))
	if r, _ = f.load(); len(r.Nodes()) != 1 {
		t.Fatal("re-signed node not valid")
	}
}

func TestScopeVersions(t *testing.T) {
	f := newFx(t)
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, f.scope(2, "node-b"))
	r, rules := f.load()
	if r.ScopeRecord().GetVersion() != 2 || rules[0] != "S4" {
		t.Fatalf("highest version: %d %v", r.ScopeRecord().GetVersion(), rules)
	}
	// Two different records at the top version: both out, the next one wins.
	i := f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, f.scope(2, "node-a"))
	r, rules = f.load()
	if r.ScopeRecord().GetVersion() != 1 || rules[i] != "S4" {
		t.Fatalf("conflict: %v %v", r.ScopeRecord(), rules)
	}
}

func TestReEnrolmentLatestWins(t *testing.T) {
	f := newFx(t)
	fresh, _ := idkey.GenerateKey()
	f.revoke(f.admin, f.b, "node-b")
	f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-b", fresh, "mailboxeeeeeeeeeeeee", 5))
	r, _ := f.load()
	if v, ok := r.Node("node-b"); !ok || v.KeyID != fresh.PublicKey().KeyID() {
		t.Fatal("re-enrolled node-b not valid with its new key")
	}
}

func TestVerifyLease(t *testing.T) {
	f := newFx(t)
	r, _ := f.load()
	lease := &thalmeshv1.LeaseRecord{Scope: tScope, Role: "hub", HolderNode: "node-a", Epoch: 3}
	good, _ := Sign(f.a, thalmeshv1.RecordType_RECORD_TYPE_LEASE, lease)
	if l, err := r.VerifyLease(good); err != nil || l.GetEpoch() != 3 {
		t.Fatalf("good lease: %v", err)
	}
	byOther, _ := Sign(f.b, thalmeshv1.RecordType_RECORD_TYPE_LEASE, lease)
	notAllowed, _ := Sign(f.b, thalmeshv1.RecordType_RECORD_TYPE_LEASE,
		&thalmeshv1.LeaseRecord{Scope: tScope, Role: "hub", HolderNode: "node-b"})
	for _, sr := range []*thalmeshv1.SignedRecord{byOther, notAllowed} {
		if _, err := r.VerifyLease(sr); err != ErrLease {
			t.Fatalf("bad lease accepted: %v", err)
		}
	}
}

func TestRevocationSigners(t *testing.T) {
	// admin-2 revokes admin-1: admin-1 is out, and so is everything it
	// signed, including its own revocation of node-b.
	f := newFx(t)
	admin2, _ := idkey.GenerateKey()
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, f.adminRec(admin2))
	byOld := len(f.records)
	f.revoke(f.admin, f.b, "node-b")
	f.revoke(admin2, f.admin, "")
	r, rules := f.load()
	if r.IsAdmin(f.admin.PublicKey().KeyID()) || !r.IsAdmin(admin2.PublicKey().KeyID()) {
		t.Fatal("admin-on-admin revocation not applied")
	}
	if r.IsRevoked(f.b.PublicKey().KeyID()) || rules[byOld] != "V1" {
		t.Fatalf("revocation by a revoked admin counted: %v", rules)
	}
	// Two admins revoking each other are both out.
	f.revoke(f.admin, admin2, "")
	if r, _ = f.load(); r.IsAdmin(admin2.PublicKey().KeyID()) || r.IsAdmin(f.admin.PublicKey().KeyID()) {
		t.Fatal("mutual revocation left an admin valid")
	}
}

func TestRevocationFieldsAndRoot(t *testing.T) {
	f := newFx(t)
	rootID := f.root.PublicKey().KeyID()
	i := f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{Scope: tScope, KeyId: rootID[:]})
	bid := f.b.PublicKey().KeyID()
	j := f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: tScope, KeyId: bid[:], NodeId: "node-b", Mailbox: "mailboxaaaaaaaaaaaaa"}) // node-a's mailbox
	k := f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: tScope, KeyId: bid[:], NatsUser: "*"})
	r, rules := f.load()
	if rules[i] != "V3" || rules[j] != "V4" || rules[k] != "V4" || r.IsRevoked(bid) {
		t.Fatalf("rules %v", rules)
	}
	// A root-signed node record is not valid: node records come from admins.
	n := f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_NODE, f.node("node-r", f.root, "mailboxrrrrrrrrrrrrr", 1))
	if _, rules = f.load(); rules[n] != "N1" {
		t.Fatalf("root-signed node: %v", rules)
	}
}

func TestAdminRecordRules(t *testing.T) {
	f := newFx(t)
	user := "U" + strings.Repeat("M", 55)
	a2, _ := idkey.GenerateKey()
	a3, _ := idkey.GenerateKey()
	rec := func(k *idkey.PrivateKey, u, label string) *thalmeshv1.AdminRecord {
		a := f.adminRec(k)
		a.NatsUser, a.Label = u, label
		return a
	}
	bad := f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, rec(a2, "not-an-nkey", "x"))
	d1 := f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, rec(a3, user, "x"))
	d2 := f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, rec(a3, "", "x")) // fewer fields: not kept
	n := f.add(f.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, func() *thalmeshv1.NodeRecord {
		k, _ := idkey.GenerateKey()
		nr := f.node("node-m", k, "mailboxmmmmmmmmmmmmm", 1)
		nr.NatsUser = user
		return nr
	}())
	r, rules := f.load()
	if rules[bad] != "A2" || rules[d2] != "A2" || rules[d1] != "" || rules[n] != "N4" || !r.IsAdmin(a3.PublicKey().KeyID()) {
		t.Fatalf("rules %v", rules)
	}
	// Two admins with one NATS user are both refused.
	f.add(f.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, rec(a2, user, "y"))
	if r, _ = f.load(); r.IsAdmin(a3.PublicKey().KeyID()) || r.IsAdmin(a2.PublicKey().KeyID()) {
		t.Fatal("shared admin NATS user accepted")
	}
}
