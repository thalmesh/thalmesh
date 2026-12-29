// Package pairing implements enrolment with a commit-then-reveal pairing
// code (contracts 1.7, SPEC.md section 5).
//
// The new device first shows only C = SHA-256("thalmesh.v1.join-commit" ||
// 0x00 || R), where R is its serialized JoinRequest. The approver answers
// with a challenge: a 16-byte random nonce, the key id of the scope root it
// will enrol the device under, and the key id of the approving admin. The
// device answers exactly one challenge per R; only then does it reveal R,
// and both show the six digits of SAS(R, challenge). Whoever relays the
// messages has to fix C before seeing the challenge, and the challenge
// before seeing R, and gets one challenge per R, so it can neither search
// for a request of its own that shows the same digits nor try roots of its
// own: one attempt matches with probability 10^-6. The approver signs the
// whole bundle with the admin key the challenge named, and the device
// accepts only that.
package pairing

import (
	"crypto/sha256"
	"encoding/binary"
	"errors"
	"fmt"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// Contexts of contracts 1.7.
const (
	CommitContext = "thalmesh.v1.join-commit"
	SASContext    = "thalmesh.v1.SAS"
)

// NonceLen is the length of device_nonce and approver_nonce.
const NonceLen = 16

// Commitment returns C for the serialized JoinRequest r.
func Commitment(r []byte) []byte {
	return hashWithContext(CommitContext, r)
}

// SAS returns the six digits both sides show:
// u32be(SHA-256("thalmesh.v1.SAS" || 0x00 || r || approver_nonce ||
// root_key_id || admin_key_id)[0:4]) mod 10^6, zero-padded, over the
// challenge this side sent or received.
func SAS(r []byte, ch *thalmeshv1.JoinChallenge) string {
	in := make([]byte, 0, len(r)+NonceLen+2*idkey.KeyIDLen)
	in = append(in, r...)
	in = append(in, ch.GetApproverNonce()...)
	in = append(in, ch.GetRootKeyId()...)
	in = append(in, ch.GetAdminKeyId()...)
	h := hashWithContext(SASContext, in)
	return fmt.Sprintf("%06d", binary.BigEndian.Uint32(h[:4])%1_000_000)
}

// checkChallenge checks the lengths of a challenge's fields.
func checkChallenge(ch *thalmeshv1.JoinChallenge) error {
	if len(ch.GetApproverNonce()) != NonceLen || len(ch.GetRootKeyId()) != idkey.KeyIDLen ||
		len(ch.GetAdminKeyId()) != idkey.KeyIDLen {
		return errors.New("pairing: bad challenge")
	}
	return nil
}

func hashWithContext(context string, msg []byte) []byte {
	h := sha256.New()
	h.Write([]byte(context))
	h.Write([]byte{0})
	h.Write(msg)
	return h.Sum(nil)
}
