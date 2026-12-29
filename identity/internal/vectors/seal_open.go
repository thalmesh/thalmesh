package vectors

import (
	"errors"
	"math"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/epoch"
	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/internal/sealcore"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/seal"
)

type openSpec struct {
	name    string
	env     *thalmeshv1.Envelope
	records []*thalmeshv1.SignedRecord
	key     string
	rule    int // 0: must open
}

// crafted encrypts a SignedBody built by hand (any signature value or
// algorithm), padded as Seal pads, under the header derived from b.
func crafted(name string, b *thalmeshv1.Body, sig *thalmeshv1.Signature) *thalmeshv1.Envelope {
	raw := marshal(b)
	header, err := seal.HeaderFor(raw)
	if err != nil {
		panic(err)
	}
	padded, bucket, err := sealcore.Pad(&thalmeshv1.SignedBody{Body: raw, Signature: sig})
	if err != nil {
		panic(err)
	}
	header.SizeBucket = bucket
	env, err := sealcore.Encrypt(header, padded, []sealcore.Recipient{recipient()}, randoms(name))
	if err != nil {
		panic(err)
	}
	return env
}

func bodySig(signer *idkey.PrivateKey, b *thalmeshv1.Body, high bool) *thalmeshv1.Signature {
	v, _ := signer.Sign(seal.BodyContext, marshal(b))
	if high {
		v = highSBytes(v)
	}
	return &thalmeshv1.Signature{Algorithm: thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256,
		KeyId: keyID(signer), Value: v}
}

func tweak(env *thalmeshv1.Envelope, f func(e *thalmeshv1.Envelope)) *thalmeshv1.Envelope {
	e := proto.Clone(env).(*thalmeshv1.Envelope)
	f(e)
	return e
}

func openCases() []OpenCase {
	nodeA, nodeB := Key("node-a"), Key("node-b")
	small := vectorBody("node-a", 16, false, 3_600_001)
	_, good := sealVec("open: valid", nodeA, small, nil)
	_, wrongSigner := sealVec("open: signed by node-b for node-a", nodeB, small, nil)
	_, stranger := sealVec("open: signed outside the roster", Key("stranger"), small, nil)
	unbound, _ := seal.HeaderFor(marshal(small))
	unbound.ExpiresAtUnixMs += 60_000
	_, badBinding := sealVec("open: header expiry not the body's", nodeA, small, unbound)
	huge := proto.Clone(small).(*thalmeshv1.Body)
	huge.ExpiresAtUnixMs = math.MaxInt64
	overflowHeader, _ := seal.HeaderFor(marshal(small))
	_, overflow := sealVec("open: body expiry overflows", nodeA, huge, overflowHeader)
	negative := proto.Clone(small).(*thalmeshv1.Body)
	negative.ExpiresAtUnixMs = -60_000
	zeroHeader, _ := seal.HeaderFor(marshal(small))
	zeroHeader.ExpiresAtUnixMs = 0 // what a clamping sender would put
	_, negExpiry := sealVec("open: negative body expiry", nodeA, negative, zeroHeader)
	badAlg := bodySig(nodeA, small, false)
	badAlg.Algorithm = 2
	wrongSize, err := sealcore.Encrypt(proto.Clone(good.GetHeader()).(*thalmeshv1.RoutingHeader), make([]byte, 1000),
		[]sealcore.Recipient{recipient()}, randoms("open: short plaintext"))
	if err != nil {
		panic(err)
	}
	badUTF8 := rawBodyEnvelope("open: invalid UTF-8", nodeA, invalidUTF8(marshal(small), "check"))
	healthy := base().list
	revoked := append(append([]*thalmeshv1.SignedRecord{}, healthy...), revocation(Key("admin-1"), nodeA, "node-a"))
	specs := []openSpec{
		{"valid", good, healthy, "node-b-1", 0},
		{"high S inside the envelope (valid)", crafted("open: high S", small, bodySig(nodeA, small, true)), healthy, "node-b-1", 0},
		{"schema_major 2", tweak(good, func(e *thalmeshv1.Envelope) { e.Header.SchemaMajor = 2 }), healthy, "node-b-1", 1},
		{"header changed after sealing", tweak(good, func(e *thalmeshv1.Envelope) { e.Header.Once = true }), healthy, "node-b-1", 3},
		{"no key for any wrap", good, healthy, "node-a-1", 3},
		{"ciphertext changed", tweak(good, func(e *thalmeshv1.Envelope) { e.Payload.Ciphertext[10] ^= 1 }), healthy, "node-b-1", 3},
		{"wrapped key changed", tweak(good, func(e *thalmeshv1.Envelope) { e.Payload.Recipients[0].WrappedKey[3] ^= 1 }), healthy, "node-b-1", 3},
		{"enc changed", tweak(good, func(e *thalmeshv1.Envelope) { e.Payload.Recipients[0].Enc[40] ^= 1 }), healthy, "node-b-1", 3},
		{"enc not a point", tweak(good, func(e *thalmeshv1.Envelope) { e.Payload.Recipients[0].Enc = append([]byte{4}, make([]byte, 64)...) }), healthy, "node-b-1", 3},
		{"nonce of 11 bytes", tweak(good, func(e *thalmeshv1.Envelope) { e.Payload.Nonce = e.Payload.Nonce[:11] }), healthy, "node-b-1", 3},
		{"unknown size bucket", tweak(good, func(e *thalmeshv1.Envelope) { e.Header.SizeBucket = 257 }), healthy, "node-b-1", 3},
		{"plaintext not its bucket size", wrongSize, healthy, "node-b-1", 3},
		{"unknown suite", tweak(good, func(e *thalmeshv1.Envelope) { e.Payload.Suite = 2 }), healthy, "node-b-1", 3},
		{"unknown signature algorithm", crafted("open: unknown algorithm", small, badAlg), healthy, "node-b-1", 4},
		{"signer revoked", good, revoked, "node-b-1", 4},
		{"signer outside the roster", stranger, healthy, "node-b-1", 4},
		{"signer is not Body.node", wrongSigner, healthy, "node-b-1", 5},
		{"header not bound to the body", badBinding, healthy, "node-b-1", 6},
		{"body expiry overflows the header rounding", overflow, healthy, "node-b-1", 6},
		{"negative body expiry under a header expiry of 0", negExpiry, healthy, "node-b-1", 6},
		{"body with a string that is not UTF-8", badUTF8, healthy, "node-b-1", 5},
	}
	var out []OpenCase
	for _, s := range specs {
		out = append(out, openCase(s))
	}
	return out
}

type oneKey struct{ k epoch.Key }

func (o oneKey) ByID(id idkey.KeyID) (epoch.Key, bool) { return o.k, id == o.k.ID }

// openCase opens with Go and checks the outcome is the intended one.
func openCase(s openSpec) OpenCase {
	r, _ := roster.Load(roster.RootKey{Scope: Scope, PublicKey: Key("root").PublicKey()}, s.records, Now)
	c := OpenCase{Name: s.name, Envelope: Hex(marshal(s.env)), EpochPrivate: Hex(scalar("epoch " + s.key))}
	for _, sr := range s.records {
		c.RosterRecords = append(c.RosterRecords, Hex(marshal(sr)))
	}
	got, err := seal.Open(s.env, oneKey{EpochKey(s.key, 0)}, r)
	var re *seal.RuleError
	switch {
	case err == nil && s.rule == 0:
		c.OK, c.SignerNode, c.Body = true, got.SignerNode, Hex(got.BodyBytes)
	case errors.As(err, &re) && re.Rule == s.rule:
		c.Rule = re.Rule
	default:
		panic("vectors: open case " + s.name + ": " + errString(err))
	}
	return c
}

func errString(err error) string {
	if err == nil {
		return "opened, but a rule was intended"
	}
	return err.Error()
}

// rawBodyEnvelope seals body bytes the Go encoder would not produce, with
// the header of the well-formed small body.
func rawBodyEnvelope(name string, signer *idkey.PrivateKey, raw []byte) *thalmeshv1.Envelope {
	header, err := seal.HeaderFor(marshal(vectorBody("node-a", 16, false, 3_600_001)))
	if err != nil {
		panic(err)
	}
	env, err := sealcore.SealWith(sealcore.Input{Body: raw, Recipients: []sealcore.Recipient{recipient()}, Signer: signer}, header, randoms(name))
	if err != nil {
		panic(err)
	}
	return env
}
