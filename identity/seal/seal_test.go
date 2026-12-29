package seal

import (
	"crypto/elliptic"
	"errors"
	"math"
	"math/big"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/epoch"
	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/internal/sealcore"
	"github.com/thalmesh/thalmesh/identity/roster"
)

type world struct {
	root, admin, a, b *idkey.PrivateKey
	records           []*thalmeshv1.SignedRecord
	bKey              epoch.Key
}

type keyMap map[idkey.KeyID]epoch.Key

func (m keyMap) ByID(id idkey.KeyID) (epoch.Key, bool) { k, ok := m[id]; return k, ok }

func newWorld(t *testing.T) *world {
	w := &world{}
	for _, k := range []**idkey.PrivateKey{&w.root, &w.admin, &w.a, &w.b} {
		*k, _ = idkey.GenerateKey()
	}
	w.sign(t, w.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
		Scope: "scope-a", AdminPublicKey: w.admin.PublicKey().Bytes(), KeyId: id(w.admin)})
	for i, k := range []*idkey.PrivateKey{w.a, w.b} {
		c := string(rune('a' + i))
		w.sign(t, w.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
			Scope: "scope-a", NodeId: "node-" + c, Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
			IdentityPublicKey: k.PublicKey().Bytes(), KeyId: id(k), Mailbox: "mailbox" + strings.Repeat(c, 13),
			NatsUser: "U" + strings.Repeat(strings.ToUpper(c), 55)})
	}
	w.bKey, _ = epoch.Generate(0)
	return w
}

func id(k *idkey.PrivateKey) []byte { x := k.PublicKey().KeyID(); return x[:] }

func (w *world) sign(t *testing.T, s idkey.Signer, typ thalmeshv1.RecordType, m proto.Message) {
	sr, err := roster.Sign(s, typ, m)
	if err != nil {
		t.Fatal(err)
	}
	w.records = append(w.records, sr)
}

func (w *world) roster() *roster.Roster {
	r, _ := roster.Load(roster.RootKey{Scope: "scope-a", PublicKey: w.root.PublicKey()}, w.records, 0)
	return r
}

func body(node string, payload int) *thalmeshv1.Body {
	return &thalmeshv1.Body{
		EnvelopeId: []byte("0123456789abcdef"), Scope: "scope-a", Node: node, Lane: "check", Seq: 1,
		SentAtUnixMs: 1_800_000_000_000, ExpiresAtUnixMs: 1_800_000_000_001, Kind: "assistant.note",
		Payload: make([]byte, payload),
	}
}

func (w *world) seal(t *testing.T, signer idkey.Signer, b *thalmeshv1.Body) *thalmeshv1.Envelope {
	raw, _ := proto.Marshal(b)
	env, err := Seal(Input{
		Body:       raw,
		Recipients: []Recipient{{EpochKeyID: w.bKey.ID, PublicKey: w.bKey.PublicKey()}},
		Signer:     signer,
	})
	if err != nil {
		t.Fatal(err)
	}
	return env
}

func rule(t *testing.T, err error, want int) {
	t.Helper()
	var re *RuleError
	if !errors.As(err, &re) || re.Rule != want {
		t.Fatalf("got %v, want rule %d", err, want)
	}
}

func TestRoundTripAndBuckets(t *testing.T) {
	w := newWorld(t)
	for _, c := range []struct {
		payload int
		bucket  thalmeshv1.SizeBucket
	}{{10, thalmeshv1.SizeBucket_SIZE_BUCKET_1K}, {2000, thalmeshv1.SizeBucket_SIZE_BUCKET_4K}, {60000, thalmeshv1.SizeBucket_SIZE_BUCKET_64K}} {
		env := w.seal(t, w.a, body("node-a", c.payload))
		if env.GetHeader().GetSizeBucket() != c.bucket {
			t.Fatalf("payload %d: bucket %v", c.payload, env.GetHeader().GetSizeBucket())
		}
		got, err := Open(env, keyMap{w.bKey.ID: w.bKey}, w.roster())
		if err != nil || got.SignerNode != "node-a" || len(got.Body.GetPayload()) != c.payload {
			t.Fatalf("open: %v", err)
		}
	}
}

func TestOpenRefusals(t *testing.T) {
	w := newWorld(t)
	keys := keyMap{w.bKey.ID: w.bKey}
	env := w.seal(t, w.a, body("node-a", 1))
	tamper := func(f func(e *thalmeshv1.Envelope)) *thalmeshv1.Envelope {
		e := proto.Clone(env).(*thalmeshv1.Envelope)
		f(e)
		return e
	}
	_, err := Open(tamper(func(e *thalmeshv1.Envelope) { e.Header.SchemaMajor = 2 }), keys, w.roster())
	rule(t, err, 1)
	_, err = Open(tamper(func(e *thalmeshv1.Envelope) { e.Header.Once = true }), keys, w.roster())
	rule(t, err, 3) // the header is AAD: any change fails to open
	_, err = Open(env, keyMap{}, w.roster())
	rule(t, err, 3)
	// Signed by node-b while Body.node says node-a.
	_, err = Open(w.seal(t, w.b, body("node-a", 1)), keys, w.roster())
	rule(t, err, 5)
	// Signed by a key outside the roster.
	stranger, _ := idkey.GenerateKey()
	_, err = Open(w.seal(t, stranger, body("node-a", 1)), keys, w.roster())
	rule(t, err, 4)
	// Revoked signer.
	w.sign(t, w.admin, thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{Scope: "scope-a", KeyId: id(w.a)})
	_, err = Open(env, keys, w.roster())
	rule(t, err, 4)
}

func TestHeaderBinding(t *testing.T) {
	w := newWorld(t)
	b := body("node-a", 1)
	raw, _ := proto.Marshal(b)
	rnd, _ := sealcore.NewRandoms(1)
	header, _ := HeaderFor(raw)
	header.EnvelopeId = []byte("fedcba9876543210")
	env, err := sealcore.SealWith(Input{
		Body:       raw,
		Recipients: []Recipient{{EpochKeyID: w.bKey.ID, PublicKey: w.bKey.PublicKey()}},
		Signer:     w.a,
	}, header, rnd)
	if err != nil {
		t.Fatal(err)
	}
	_, err = Open(env, keyMap{w.bKey.ID: w.bKey}, w.roster())
	rule(t, err, 6)
}

func TestSenderRules(t *testing.T) {
	ok := body("node-a", 1)
	cases := map[string]func(b *thalmeshv1.Body){
		"short envelope id":  func(b *thalmeshv1.Body) { b.EnvelopeId = b.EnvelopeId[:15] },
		"no sent_at":         func(b *thalmeshv1.Body) { b.SentAtUnixMs = 0 },
		"expiry before sent": func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = b.SentAtUnixMs - 1 },
		"expiry over 7 days": func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = b.SentAtUnixMs + MaxLifeMs + 1 },
		"expiry overflows":   func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = math.MaxInt64 },
		"bad scope":          func(b *thalmeshv1.Body) { b.Scope = "Scope A" },
	}
	for name, edit := range cases {
		b := proto.Clone(ok).(*thalmeshv1.Body)
		edit(b)
		raw, _ := proto.Marshal(b)
		if _, err := HeaderFor(raw); err != ErrSender {
			t.Errorf("%s: got %v", name, err)
		}
	}
	raw, _ := proto.Marshal(ok)
	if h, err := HeaderFor(raw); err != nil || h.GetExpiresAtUnixMs() != 1_800_000_060_000 {
		t.Fatalf("good body: %v", err)
	}
}

type highSigner struct{ *idkey.PrivateKey }

// Sign returns the high-S form, as a Secure Enclave key does half the time.
func (h highSigner) Sign(c string, m []byte) ([]byte, error) {
	sig, _ := h.PrivateKey.Sign(c, m)
	n := elliptic.P256().Params().N
	new(big.Int).Sub(n, new(big.Int).SetBytes(sig[32:])).FillBytes(sig[32:])
	return sig, nil
}

type derSigner struct{ *idkey.PrivateKey }

func (d derSigner) Sign(string, []byte) ([]byte, error) { return make([]byte, 71), nil }

func TestSealNormalisesSignerOutput(t *testing.T) {
	w := newWorld(t)
	env := w.seal(t, highSigner{w.a}, body("node-a", 1))
	if _, err := Open(env, keyMap{w.bKey.ID: w.bKey}, w.roster()); err != nil {
		t.Fatalf("high-S signer: %v", err)
	}
	raw, _ := proto.Marshal(body("node-a", 1))
	_, err := Seal(Input{Body: raw, Signer: derSigner{w.a},
		Recipients: []Recipient{{EpochKeyID: w.bKey.ID, PublicKey: w.bKey.PublicKey()}}})
	if err != idkey.ErrSignatureForm {
		t.Fatalf("DER-shaped signature sealed: %v", err)
	}
}

func TestHeaderExpiry(t *testing.T) {
	for in, want := range map[int64]int64{0: 0, 60_000: 60_000, 60_001: 120_000} {
		if got, ok := HeaderExpiry(in); !ok || got != want {
			t.Fatalf("HeaderExpiry(%d) = %d, %v", in, got, ok)
		}
	}
	for _, in := range []int64{-1, math.MaxInt64, math.MaxInt64 - 59_998} {
		if _, ok := HeaderExpiry(in); ok {
			t.Fatalf("HeaderExpiry(%d) has a header form", in)
		}
	}
	if got, ok := HeaderExpiry(math.MaxInt64 - 59_999); !ok || got%60_000 != 0 {
		t.Fatal("largest expiry that still rounds")
	}
}
