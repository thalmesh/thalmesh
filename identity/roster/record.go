// Package roster verifies the signed records of a scope's roster
// (contracts 1.4, SPEC.md section 3) and answers the questions senders and
// receivers ask of it: which nodes are enrolled and not revoked, with which
// keys, mailboxes and NATS users, and which epoch key to wrap to.
//
// The ROSTER bucket on the hubs is only storage. Load verifies every record
// against the scope root key pinned in the reader's config.
package roster

import (
	"errors"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// RecordContext is the signature context of every roster record.
const RecordContext = "thalmesh.v1.RosterRecord"

// SignatureInput returns the signed bytes of a record without the context:
// u8(type) || record. idkey adds "thalmesh.v1.RosterRecord" || 0x00 in
// front, so the full input is the one roster.proto documents.
func SignatureInput(t thalmeshv1.RecordType, record []byte) []byte {
	in := make([]byte, 0, 1+len(record))
	in = append(in, byte(t))
	return append(in, record...)
}

// Sign serializes m and signs it as a record of type t.
func Sign(s idkey.Signer, t thalmeshv1.RecordType, m proto.Message) (*thalmeshv1.SignedRecord, error) {
	if t <= thalmeshv1.RecordType_RECORD_TYPE_UNSPECIFIED || t > 255 {
		return nil, errors.New("roster: bad record type")
	}
	raw, err := proto.MarshalOptions{Deterministic: true}.Marshal(m)
	if err != nil {
		return nil, err
	}
	sig, err := idkey.SignNormalized(s, RecordContext, SignatureInput(t, raw))
	if err != nil {
		return nil, err
	}
	id := s.PublicKey().KeyID()
	return &thalmeshv1.SignedRecord{
		Type:   t,
		Record: raw,
		Signature: &thalmeshv1.Signature{
			Algorithm: thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256,
			KeyId:     id[:],
			Value:     sig,
		},
	}, nil
}

// signerID returns the record's signer key id, or false when the signature
// block is missing, of an unknown algorithm, or malformed.
func signerID(sr *thalmeshv1.SignedRecord) (idkey.KeyID, bool) {
	sig := sr.GetSignature()
	if sig.GetAlgorithm() != thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256 {
		return idkey.KeyID{}, false
	}
	return idkey.KeyIDFromBytes(sig.GetKeyId())
}

// verifiedBy reports whether sr's signature verifies under pub, and that
// the signature names pub's key id.
func verifiedBy(sr *thalmeshv1.SignedRecord, pub idkey.PublicKey) bool {
	id, ok := signerID(sr)
	if !ok || id != pub.KeyID() {
		return false
	}
	return pub.Verify(RecordContext, SignatureInput(sr.GetType(), sr.GetRecord()), sr.GetSignature().GetValue())
}
