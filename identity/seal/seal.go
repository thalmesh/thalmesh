// Package seal seals and opens envelopes (contracts 1.6, SPEC.md section
// 6): the SignedBody is padded to exactly its size bucket and encrypted once
// under a fresh content key, which is wrapped with HPKE to each recipient's
// epoch key. The routing header is bound in as additional data, as a
// canonical byte string, never a protobuf re-encoding.
package seal

import (
	"errors"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/internal/sealcore"
)

// BodyContext is the signature context of a Body (receiver rule 4).
const BodyContext = sealcore.BodyContext

// MaxLifeMs is the longest a Body may live: expiry at most sent_at + 7 days.
const MaxLifeMs = 7 * 24 * 60 * 60 * 1000

// Recipient is one epoch public key to wrap the content key to.
type Recipient = sealcore.Recipient

// Input is what Seal needs: the serialized Body, the destination's epoch
// keys (v1: exactly one) and the sender's identity key.
type Input = sealcore.Input

// ErrSender reports a Body that breaks a sender rule, so no receiver would
// accept the envelope.
var ErrSender = errors.New("seal: body breaks a sender rule")

// Seal checks the Body against the sender rules, derives the routing header
// from it (schema 1, scope, envelope_id, once, expiry rounded up to the
// minute), and seals with fresh randoms that are cleared afterwards.
func Seal(in Input) (*thalmeshv1.Envelope, error) {
	header, err := HeaderFor(in.Body)
	if err != nil {
		return nil, err
	}
	rnd, err := sealcore.NewRandoms(len(in.Recipients))
	if err != nil {
		return nil, err
	}
	defer rnd.Clear()
	return sealcore.SealWith(in, header, rnd)
}

// HeaderFor parses a serialized Body, checks the sender rules and returns
// the routing header for it (size_bucket is set by the seal). The rules: a
// 16-byte envelope_id, a valid scope token, sent_at set, and an expiry that
// is 0 (the 7-day default) or between sent_at and sent_at + 7 days.
func HeaderFor(body []byte) (*thalmeshv1.RoutingHeader, error) {
	var b thalmeshv1.Body
	if err := proto.Unmarshal(body, &b); err != nil {
		return nil, ErrSender
	}
	exp := b.GetExpiresAtUnixMs()
	sent := b.GetSentAtUnixMs()
	headerExp, ok := sealcore.HeaderExpiry(exp)
	switch {
	case len(b.GetEnvelopeId()) != 16, !sealcore.ValidScope(b.GetScope()), sent <= 0, !ok:
		return nil, ErrSender
	case exp != 0 && (exp < sent || exp-sent > MaxLifeMs):
		return nil, ErrSender
	}
	return &thalmeshv1.RoutingHeader{
		SchemaMajor: 1, Scope: b.GetScope(), EnvelopeId: b.GetEnvelopeId(),
		Once: b.GetOnce(), ExpiresAtUnixMs: headerExp,
	}, nil
}

// HeaderAAD returns the canonical additional data of a routing header.
func HeaderAAD(h *thalmeshv1.RoutingHeader) ([]byte, error) { return sealcore.HeaderAAD(h) }

// HeaderExpiry rounds a Body expiry up to the minute; ok is false when it
// has no header form (negative, or rounding would overflow).
func HeaderExpiry(ms int64) (int64, bool) { return sealcore.HeaderExpiry(ms) }

// BucketSize returns the exact plaintext length of a bucket, or 0.
func BucketSize(b thalmeshv1.SizeBucket) int { return sealcore.BucketSize(b) }

// ErrTooLarge reports a body that fits no bucket exactly.
var ErrTooLarge = sealcore.ErrTooLarge
