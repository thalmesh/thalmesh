package epoch

import (
	"crypto/hpke"
	"errors"
	"math"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

const day = int64(24 * 60 * 60 * 1000)

func keyAt(t *testing.T, created int64) Key {
	k, err := Generate(created)
	if err != nil {
		t.Fatal(err)
	}
	return k
}

func TestDeletable(t *testing.T) {
	k0, k1, k2 := keyAt(t, 0), keyAt(t, 1*day), keyAt(t, 2*day)
	k0.SupersededAtUnixMs = 1*day + 5 // when k1's publish succeeded
	k1.SupersededAtUnixMs = 2*day + 5
	keys := []Key{k2, k0, k1}
	if got := Deletable(keys, 9*day+4); len(got) != 0 {
		t.Fatalf("too early: %v", got)
	}
	if got := Deletable(keys, 9*day+5); !slices.Equal(got, []idkey.KeyID{k0.ID}) {
		t.Fatalf("k0 must go 8 days after k1 was published: %v", got)
	}
	// A key whose successor was never published stays.
	k3 := keyAt(t, 3*day)
	if got := Deletable([]Key{keyAt(t, 0), k3}, 100*day); len(got) != 0 {
		t.Fatalf("unsuperseded key deleted: %v", got)
	}
	// A phone closed for 20 days keeps its last key.
	if got := Deletable([]Key{k0}, 100*day); len(got) != 0 {
		t.Fatal("newest key deleted")
	}
}

func TestDue(t *testing.T) {
	k := keyAt(t, 0)
	if !Due(nil, 0, NodeInterval) || Due([]Key{k}, day-1, NodeInterval) || !Due([]Key{k}, day, NodeInterval) {
		t.Fatal("node interval")
	}
	if !Due([]Key{k}, 6*60*60*1000, AppInterval) {
		t.Fatal("app interval")
	}
}

type recorder struct{ recs []*thalmeshv1.SignedRecord }

func (r *recorder) PublishEpochKey(rec *thalmeshv1.SignedRecord) error {
	r.recs = append(r.recs, rec)
	return nil
}

func TestRotateStoreAndOpen(t *testing.T) {
	root, _ := idkey.GenerateKey()
	admin, _ := idkey.GenerateKey()
	node, _ := idkey.GenerateKey()
	st := &FileStore{Dir: t.TempDir()}
	pub := &recorder{}
	var current Key
	for d := int64(0); d < 12; d++ {
		res, err := Rotate(st, node, "scope-a", "node-a", pub, d*day, NodeInterval)
		if err != nil {
			t.Fatal(err)
		}
		current = res.Current
	}
	keys, _, _ := st.List()
	// Keys of days 0..11; key d is superseded on day d+1 and goes on day
	// d+9: day 11 has deleted the keys of days 0, 1 and 2.
	if len(keys) != 9 || len(pub.recs) != 12 { // one publish per call
		t.Fatalf("held %d keys, published %d", len(keys), len(pub.recs))
	}
	// The record verifies in a roster that enrols node-a.
	recs := []*thalmeshv1.SignedRecord{
		mustSign(t, root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, adminRecord(admin)),
		mustSign(t, admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, nodeRecord(node)),
		pub.recs[len(pub.recs)-1],
	}
	r, rej := roster.Load(roster.RootKey{Scope: "scope-a", PublicKey: root.PublicKey()}, recs, 11*day)
	if len(rej) != 0 {
		t.Fatalf("rejected: %v", rej)
	}
	ek, ok := r.CurrentEpochKey("node-a")
	if !ok || ek.EpochKeyID != current.ID {
		t.Fatal("published key is not current")
	}
	// Seal to it; open with the key the id names, loaded from disk.
	hpub, _ := KEM().NewPublicKey(ek.PublicKey)
	ct, _ := hpke.Seal(hpub, hpke.HKDFSHA256(), hpke.AES256GCM(), nil, []byte("k"))
	held, ok := st.ByID(ek.EpochKeyID)
	if !ok {
		t.Fatal("key not on disk")
	}
	priv, _ := held.HPKE()
	if pt, err := hpke.Open(priv, hpke.HKDFSHA256(), hpke.AES256GCM(), nil, ct); err != nil || string(pt) != "k" {
		t.Fatalf("open: %v", err)
	}
	if Age(ek, 11*day+day/2) != 12*time.Hour {
		t.Fatal("age")
	}
}

func mustSign(t *testing.T, s idkey.Signer, typ thalmeshv1.RecordType, m proto.Message) *thalmeshv1.SignedRecord {
	t.Helper()
	sr, err := roster.Sign(s, typ, m)
	if err != nil {
		t.Fatal(err)
	}
	return sr
}

func adminRecord(k *idkey.PrivateKey) *thalmeshv1.AdminRecord {
	id := k.PublicKey().KeyID()
	return &thalmeshv1.AdminRecord{Scope: "scope-a", AdminPublicKey: k.PublicKey().Bytes(), KeyId: id[:]}
}

func nodeRecord(k *idkey.PrivateKey) *thalmeshv1.NodeRecord {
	id := k.PublicKey().KeyID()
	return &thalmeshv1.NodeRecord{
		Scope: "scope-a", NodeId: "node-a", Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: k.PublicKey().Bytes(), KeyId: id[:], Mailbox: "mailboxaaaaaaaaaaaaa",
		NatsUser: "U" + strings.Repeat("A", 55),
	}
}

type failing struct{ fail bool }

func (f *failing) PublishEpochKey(*thalmeshv1.SignedRecord) error {
	if f.fail {
		return errors.New("hub away")
	}
	return nil
}

func TestPublishRetriedAfterFailure(t *testing.T) {
	node, _ := idkey.GenerateKey()
	st := &FileStore{Dir: t.TempDir()}
	if _, err := Rotate(st, node, "scope-a", "node-a", &failing{}, 0, NodeInterval); err != nil {
		t.Fatal(err)
	}
	// Day 1: the new key's publish fails, so the old key is not superseded.
	if _, err := Rotate(st, node, "scope-a", "node-a", &failing{fail: true}, day, NodeInterval); err == nil {
		t.Fatal("publish failure not reported")
	}
	keys, _, _ := st.List()
	for _, k := range keys {
		if k.SupersededAtUnixMs != 0 {
			t.Fatal("superseded before the successor was published")
		}
	}
	rec := &recorder{}
	res, err := Rotate(st, node, "scope-a", "node-a", rec, day+60_000, NodeInterval)
	if err != nil || len(rec.recs) != 1 {
		t.Fatalf("not republished: %v", err)
	}
	keys, _, _ = st.List()
	if len(keys) != 2 {
		t.Fatal("a third key was made instead of publishing the second")
	}
	for _, k := range keys {
		if k.ID != res.Current.ID && k.SupersededAtUnixMs != day+60_000 {
			t.Fatalf("old key superseded at %d", k.SupersededAtUnixMs)
		}
	}
}

func TestUnreadableKeyFileDoesNotStopRotation(t *testing.T) {
	node, _ := idkey.GenerateKey()
	st := &FileStore{Dir: t.TempDir()}
	if _, err := Rotate(st, node, "scope-a", "node-a", &recorder{}, 0, NodeInterval); err != nil {
		t.Fatal(err)
	}
	bad := filepath.Join(st.Dir, strings.Repeat("ab", 16)+".key")
	if err := os.WriteFile(bad, []byte("not a key"), 0o600); err != nil {
		t.Fatal(err)
	}
	res, err := Rotate(st, node, "scope-a", "node-a", &recorder{}, 2*day, NodeInterval)
	if err != nil || len(res.Unreadable) != 1 || res.Current.CreatedAtUnixMs != 2*day {
		t.Fatalf("rotation stopped: %v, %d unreadable", err, len(res.Unreadable))
	}
}

func TestDeletableSaturates(t *testing.T) {
	old, cur := keyAt(t, 0), keyAt(t, day)
	old.SupersededAtUnixMs = math.MaxInt64 - 5 // superseded + 8 d would overflow
	if got := Deletable([]Key{old, cur}, math.MaxInt64); len(got) != 0 {
		t.Fatalf("overflowing superseded_at deleted: %v", got)
	}
}
