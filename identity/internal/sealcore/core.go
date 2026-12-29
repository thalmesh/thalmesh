package sealcore

// Seal construction with injected randoms; see the package comment.

import (
	"bytes"
	"crypto/ecdh"
	"crypto/rand"
	"errors"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// BodyContext is the signature context of a Body (thalmesh-messaging
// envelope.proto, receiver rule 4).
const BodyContext = "thalmesh.v1.SignedBody"

// Recipient is one epoch public key to wrap the content key to.
type Recipient struct {
	EpochKeyID idkey.KeyID
	PublicKey  []byte // SEC1
}

// Randoms are every random input of a seal. Package seal draws fresh ones
// for each envelope (NewRandoms) and clears them after; the shared vectors
// fix them so that Go, C# and Swift produce byte-identical envelopes.
type Randoms struct {
	ContentKey []byte   // 32 bytes
	Nonce      []byte   // 12 bytes
	Ephemeral  [][]byte // one 32-byte P-256 scalar per recipient
}

// NewRandoms draws randoms for n recipients from the CSPRNG.
func NewRandoms(n int) (Randoms, error) {
	r := Randoms{ContentKey: make([]byte, 32), Nonce: make([]byte, 12)}
	if _, err := rand.Read(r.ContentKey); err != nil {
		return r, err
	}
	if _, err := rand.Read(r.Nonce); err != nil {
		return r, err
	}
	for range n {
		k, err := ecdh.P256().GenerateKey(rand.Reader)
		if err != nil {
			return r, err
		}
		r.Ephemeral = append(r.Ephemeral, k.Bytes())
	}
	return r, nil
}

// Input is what a seal needs besides the header and the randoms.
type Input struct {
	Body       []byte // a serialized Body
	Recipients []Recipient
	Signer     idkey.Signer
}

// SealWith signs the body (checked, low S), pads the SignedBody to exactly
// its bucket, sets header.size_bucket, encrypts with the header AAD and
// wraps the content key to every recipient. header is used as given apart
// from the bucket: package seal derives it from the Body.
func SealWith(in Input, header *thalmeshv1.RoutingHeader, rnd Randoms) (*thalmeshv1.Envelope, error) {
	sig, err := idkey.SignNormalized(in.Signer, BodyContext, in.Body)
	if err != nil {
		return nil, err
	}
	kid := in.Signer.PublicKey().KeyID()
	padded, bucket, err := Pad(&thalmeshv1.SignedBody{Body: in.Body, Signature: &thalmeshv1.Signature{
		Algorithm: thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256,
		KeyId:     kid[:],
		Value:     sig,
	}})
	if err != nil {
		return nil, err
	}
	header = proto.Clone(header).(*thalmeshv1.RoutingHeader)
	header.SizeBucket = bucket
	env, err := Encrypt(header, padded, in.Recipients, rnd)
	clear(padded)
	return env, err
}

// Encrypt builds the envelope for an already padded plaintext: AES-256-GCM
// under the content key with the header AAD, and one HPKE wrap per
// recipient. The vector generator uses it to craft envelopes Seal would
// never make (wrong plaintext length, unknown algorithms).
func Encrypt(header *thalmeshv1.RoutingHeader, plaintext []byte, recipients []Recipient, rnd Randoms) (*thalmeshv1.Envelope, error) {
	if len(recipients) == 0 || len(rnd.Ephemeral) != len(recipients) ||
		len(rnd.ContentKey) != 32 || len(rnd.Nonce) != 12 {
		return nil, errors.New("seal: recipients and randoms do not match")
	}
	aad, err := HeaderAAD(header)
	if err != nil {
		return nil, err
	}
	g, err := newGCM(rnd.ContentKey)
	if err != nil {
		return nil, err
	}
	payload := &thalmeshv1.SealedPayload{
		Suite:      thalmeshv1.Suite_SUITE_HPKE_P256_SHA256_AES256GCM,
		Nonce:      bytes.Clone(rnd.Nonce),
		Ciphertext: g.Seal(nil, rnd.Nonce, plaintext, aad),
	}
	for i, rcp := range recipients {
		w, err := wrap(header.GetScope(), rcp, rnd.Ephemeral[i], aad, rnd.ContentKey)
		if err != nil {
			return nil, err
		}
		payload.Recipients = append(payload.Recipients, w)
	}
	return &thalmeshv1.Envelope{Header: header, Payload: payload}, nil
}

func wrap(scope string, rcp Recipient, ephemeral, aad, contentKey []byte) (*thalmeshv1.RecipientWrap, error) {
	pkR, err := ecdh.P256().NewPublicKey(rcp.PublicKey)
	if err != nil {
		return nil, err
	}
	if idkey.DeriveKeyID(idkey.EpochKeyIDContext, rcp.PublicKey) != rcp.EpochKeyID {
		return nil, errors.New("seal: recipient epoch_key_id does not match its public key")
	}
	skE, err := ecdh.P256().NewPrivateKey(ephemeral)
	if err != nil {
		return nil, err
	}
	enc, ct, err := hpkeSeal(pkR, skE, WrapInfo(scope, rcp.EpochKeyID[:]), aad, contentKey)
	if err != nil {
		return nil, err
	}
	return &thalmeshv1.RecipientWrap{EpochKeyId: rcp.EpochKeyID[:], Enc: enc, WrappedKey: ct}, nil
}

// Clear zeroes the randoms' secret bytes.
func (r Randoms) Clear() {
	clear(r.ContentKey)
	for _, e := range r.Ephemeral {
		clear(e)
	}
}
