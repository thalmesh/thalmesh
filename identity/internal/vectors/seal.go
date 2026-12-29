package vectors

import (
	"fmt"
	"math"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/internal/sealcore"
	"github.com/thalmesh/thalmesh/identity/seal"
)

// SealFile is testdata/seal/seal.json.
type SealFile struct {
	Description string       `json:"description"`
	Seals       []SealCase   `json:"seals"`
	Refusals    []RefusalVec `json:"refusals"`
	Opens       []OpenCase   `json:"opens"`
}

// SealCase: from body, recipient, the given randoms and a signer that
// returns body_signature, a seal must produce exactly envelope, with the
// header derived from the body (header_aad given for debugging).
type SealCase struct {
	Name          string         `json:"name"`
	Body          string         `json:"body"`
	Recipients    []RecipientVec `json:"recipients"`
	SignerPublic  string         `json:"signer_public_key"`
	BodySignature string         `json:"body_signature"`
	ContentKey    string         `json:"content_key"`
	Nonce         string         `json:"nonce"`
	Ephemeral     []string       `json:"ephemeral"`
	SizeBucket    int32          `json:"size_bucket"`
	HeaderAAD     string         `json:"header_aad"`
	Envelope      string         `json:"envelope"`
}

// RecipientVec is one epoch key a seal wraps to, in order.
type RecipientVec struct {
	EpochKeyID string `json:"epoch_key_id"`
	PublicKey  string `json:"public_key"`
}

// RefusalVec is a body a sender must refuse to seal: reason "sender" (a
// sender rule) or "too_large" (no bucket fits exactly).
type RefusalVec struct {
	Name   string `json:"name"`
	Body   string `json:"body"`
	Reason string `json:"reason"`
}

// OpenCase: open with the receiver's epoch key and the roster from
// roster_records (root and now of roster.json, scope "scope-a"); ok with
// signer_node and body, or the receiver rule broken.
type OpenCase struct {
	Name          string   `json:"name"`
	Envelope      string   `json:"envelope"`
	EpochPrivate  string   `json:"epoch_private_scalar"`
	RosterRecords []string `json:"roster_records"`
	OK            bool     `json:"ok"`
	Rule          int      `json:"rule,omitempty"`
	SignerNode    string   `json:"signer_node,omitempty"`
	Body          string   `json:"body,omitempty"`
}

func vectorBody(node string, payload int, once bool, life int64) *thalmeshv1.Body {
	exp := int64(0)
	if life != 0 {
		exp = Now + life
	}
	return &thalmeshv1.Body{
		EnvelopeId: scalar("envelope " + node)[:16], Scope: Scope, Node: node, Lane: "check", Seq: 1,
		SentAtUnixMs: Now, ExpiresAtUnixMs: exp, Once: once, Kind: "assistant.note", Payload: make([]byte, payload),
	}
}

func randoms(name string) sealcore.Randoms {
	return randomsFor(name, 1)
}

func randomsFor(name string, n int) sealcore.Randoms {
	r := sealcore.Randoms{ContentKey: scalar("content key " + name), Nonce: scalar("nonce " + name)[:12]}
	for i := 0; i < n; i++ {
		r.Ephemeral = append(r.Ephemeral, scalar(fmt.Sprintf("ephemeral %d %s", i, name)))
	}
	return r
}

func recipient() sealcore.Recipient { return recipientOf("node-b-1") }

func recipientOf(name string) sealcore.Recipient {
	rcp := EpochKey(name, 0)
	return sealcore.Recipient{EpochKeyID: rcp.ID, PublicKey: rcp.PublicKey()}
}

// sealVec seals b with header (nil: derived from b as Seal does) to the
// default recipient.
func sealVec(name string, signer idkey.Signer, b *thalmeshv1.Body, header *thalmeshv1.RoutingHeader) (SealCase, *thalmeshv1.Envelope) {
	return sealTo(name, signer, b, header, []sealcore.Recipient{recipient()})
}

// sealTo seals b to the given recipients.
func sealTo(name string, signer idkey.Signer, b *thalmeshv1.Body, header *thalmeshv1.RoutingHeader, rcps []sealcore.Recipient) (SealCase, *thalmeshv1.Envelope) {
	raw := marshal(b)
	if header == nil {
		h, err := seal.HeaderFor(raw)
		if err != nil {
			panic(fmt.Sprintf("vectors: %s: %v", name, err))
		}
		header = h
	}
	rnd := randomsFor(name, len(rcps))
	env, err := sealcore.SealWith(sealcore.Input{Body: raw, Recipients: rcps, Signer: signer}, header, rnd)
	if err != nil {
		panic(err)
	}
	sig, _ := signer.Sign(seal.BodyContext, raw)
	aad, _ := seal.HeaderAAD(env.GetHeader())
	c := SealCase{
		Name: name, Body: Hex(raw), SignerPublic: Hex(signer.PublicKey().Bytes()), BodySignature: Hex(sig),
		ContentKey: Hex(rnd.ContentKey), Nonce: Hex(rnd.Nonce), SizeBucket: int32(env.GetHeader().GetSizeBucket()),
		HeaderAAD: Hex(aad), Envelope: Hex(marshal(env)),
	}
	for i, r := range rcps {
		c.Recipients = append(c.Recipients, RecipientVec{EpochKeyID: r.EpochKeyID.String(), PublicKey: Hex(r.PublicKey)})
		c.Ephemeral = append(c.Ephemeral, Hex(rnd.Ephemeral[i]))
	}
	return c, env
}

// SealVectors builds the seal file.
func SealVectors() SealFile {
	f := SealFile{Description: "Seal and open (contracts 1.6). body and envelope are serialized thalmesh.v1.Body and Envelope, hex; ephemeral are P-256 scalars; size_bucket is the SizeBucket enum value."}
	nodeA := Key("node-a")
	for _, c := range []struct {
		name    string
		payload int
		once    bool
		want    thalmeshv1.SizeBucket
	}{
		{"1K bucket", 16, false, thalmeshv1.SizeBucket_SIZE_BUCKET_1K},
		{"4K bucket, once", 3000, true, thalmeshv1.SizeBucket_SIZE_BUCKET_4K},
		{"16K bucket", 12000, false, thalmeshv1.SizeBucket_SIZE_BUCKET_16K},
		{"64K bucket", 40000, false, thalmeshv1.SizeBucket_SIZE_BUCKET_64K},
	} {
		sc, env := sealVec(c.name, nodeA, vectorBody("node-a", c.payload, c.once, 600_001), nil)
		mustBucket(env, c.want)
		f.Seals = append(f.Seals, sc)
	}
	two, _ := sealTo("two recipients (rollover)", nodeA, vectorBody("node-a", 16, false, 600_001), nil,
		[]sealcore.Recipient{recipientOf("node-b-1"), recipientOf("node-b-2")})
	atSent, _ := sealVec("expiry equal to sent_at", nodeA, edited(func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = Now }), nil)
	atCap, _ := sealVec("expiry at sent_at + 7 days", nodeA, edited(func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = Now + seal.MaxLifeMs }), nil)
	noExpiry, _ := sealVec("expiry 0 (the 7-day default)", nodeA, edited(func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = 0 }), nil)
	f.Seals = append(f.Seals, two, atSent, atCap, noExpiry)
	for _, gap := range []int{1, 2, 130} {
		sc, env := sealVec(fmt.Sprintf("gap %d below 1K: next bucket", gap), nodeA, bodyWithGap(1024, gap), nil)
		mustBucket(env, thalmeshv1.SizeBucket_SIZE_BUCKET_4K)
		f.Seals = append(f.Seals, sc)
	}
	f.Refusals = refusals()
	f.Opens = openCases()
	return f
}

func mustBucket(env *thalmeshv1.Envelope, want thalmeshv1.SizeBucket) {
	if env.GetHeader().GetSizeBucket() != want {
		panic(fmt.Sprintf("vectors: bucket %v, want %v", env.GetHeader().GetSizeBucket(), want))
	}
}

// bodyWithGap returns a body whose SignedBody, unpadded, is bucket - gap
// bytes long (the signature's length does not depend on its value).
func bodyWithGap(bucket, gap int) *thalmeshv1.Body {
	for n := max(0, bucket-gap-200); n < bucket; n++ {
		b := vectorBody("node-a", n, false, 600_001)
		core := marshal(&thalmeshv1.SignedBody{Body: marshal(b), Signature: &thalmeshv1.Signature{
			Algorithm: thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256,
			KeyId:     make([]byte, 16), Value: make([]byte, 64),
		}})
		if len(core) == bucket-gap {
			return b
		}
	}
	panic(fmt.Sprintf("vectors: no body for gap %d below %d", gap, bucket))
}

// edited is the small default body changed by f.
func edited(f func(b *thalmeshv1.Body)) *thalmeshv1.Body {
	b := vectorBody("node-a", 16, false, 600_001)
	f(b)
	return b
}

// refusals are bodies no sender may seal; Go's checks are asserted here.
func refusals() []RefusalVec {
	edit := edited
	cases := []struct {
		name, reason string
		b            *thalmeshv1.Body
	}{
		{"expiry after sent_at + 7 days", "sender", edit(func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = Now + seal.MaxLifeMs + 1 })},
		{"expiry before sent_at", "sender", edit(func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = Now - 1 })},
		{"expiry overflows the minute rounding", "sender", edit(func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = math.MaxInt64 })},
		{"negative expiry", "sender", edit(func(b *thalmeshv1.Body) { b.ExpiresAtUnixMs = -60_000 })},
		{"envelope_id not 16 bytes", "sender", edit(func(b *thalmeshv1.Body) { b.EnvelopeId = b.EnvelopeId[:15] })},
		{"no sent_at", "sender", edit(func(b *thalmeshv1.Body) { b.SentAtUnixMs = 0 })},
		{"negative sent_at", "sender", edit(func(b *thalmeshv1.Body) { b.SentAtUnixMs = -1; b.ExpiresAtUnixMs = 0 })},
		{"scope local (reserved)", "sender", edit(func(b *thalmeshv1.Body) { b.Scope = "local" })},
		{"too large for 64K", "too_large", vectorBody("node-a", 70_000, false, 600_001)},
		{"64K varint hole (gap 16387)", "too_large", bodyWithGap(65536, 16387)},
	}
	var out []RefusalVec
	for _, c := range cases {
		raw := marshal(c.b)
		_, err := seal.Seal(seal.Input{Body: raw, Recipients: []seal.Recipient{recipient()}, Signer: Key("node-a")})
		if want := map[string]error{"sender": seal.ErrSender, "too_large": seal.ErrTooLarge}[c.reason]; err != want {
			panic(fmt.Sprintf("vectors: refusal %q: got %v", c.name, err))
		}
		out = append(out, RefusalVec{Name: c.name, Body: Hex(raw), Reason: c.reason})
	}
	return out
}
