// Package sealcore is the seal construction with every random as an input
// (contracts 1.6). It is internal on purpose: resealing with the same
// randoms would reuse an AES-GCM nonce under the same key. Package seal
// draws fresh randoms for each envelope; only tests and the vector generator
// call this package directly.
package sealcore

import (
	"encoding/binary"
	"errors"
	"math"
	"regexp"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
)

var scopeRe = regexp.MustCompile(`^[a-z0-9][a-z0-9-]{0,31}$`)

// ValidScope reports whether s is a scope token.
func ValidScope(s string) bool { return scopeRe.MatchString(s) && s != "local" }

// ErrHeader reports a routing header that cannot be bound: a bad scope,
// an envelope_id that is not 16 bytes, or an unknown size bucket.
var ErrHeader = errors.New("seal: header scope, envelope_id or size_bucket malformed")

// HeaderAAD returns the canonical additional data of a routing header:
// "thalmesh.v1.Header" || 0x00 || u32be(schema_major) || u8(len(scope)) ||
// scope || envelope_id(16) || u8(size_bucket) || u8(once) ||
// i64be(expires_at_unix_ms). The bucket must be a known one, so its value
// fits the byte (an enum value of 257 would otherwise read as 1).
func HeaderAAD(h *thalmeshv1.RoutingHeader) ([]byte, error) {
	if !ValidScope(h.GetScope()) || len(h.GetEnvelopeId()) != 16 || BucketSize(h.GetSizeBucket()) == 0 {
		return nil, ErrHeader
	}
	out := append([]byte("thalmesh.v1.Header"), 0)
	out = binary.BigEndian.AppendUint32(out, h.GetSchemaMajor())
	out = append(out, byte(len(h.GetScope())))
	out = append(out, h.GetScope()...)
	out = append(out, h.GetEnvelopeId()...)
	out = append(out, byte(h.GetSizeBucket()))
	once := byte(0)
	if h.GetOnce() {
		once = 1
	}
	out = append(out, once)
	return binary.BigEndian.AppendUint64(out, uint64(h.GetExpiresAtUnixMs())), nil
}

// WrapInfo is the HPKE info of one wrap:
// "thalmesh.v1.wrap" || 0x00 || scope || 0x00 || epoch_key_id.
func WrapInfo(scope string, epochKeyID []byte) []byte {
	out := append([]byte("thalmesh.v1.wrap"), 0)
	out = append(append(out, scope...), 0)
	return append(out, epochKeyID...)
}

// minute is the header's expiry granularity.
const minute = 60_000

// HeaderExpiry rounds a Body expiry up to a whole minute, as the header
// carries it; 0 stays 0. A negative expiry, or one so large that rounding
// up would overflow int64, has no header form: ok is false, and a receiver
// treats it as a header mismatch (receiver rule 6).
func HeaderExpiry(bodyExpiresAtUnixMs int64) (int64, bool) {
	switch {
	case bodyExpiresAtUnixMs == 0:
		return 0, true
	case bodyExpiresAtUnixMs < 0 || bodyExpiresAtUnixMs > math.MaxInt64-(minute-1):
		return 0, false
	}
	return (bodyExpiresAtUnixMs + minute - 1) / minute * minute, true
}
