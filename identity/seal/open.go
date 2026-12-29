package seal

import (
	"bytes"
	"crypto/aes"
	"crypto/cipher"
	"crypto/hpke"
	"strconv"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/epoch"
	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/internal/sealcore"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// EpochKeys finds the receiver's own epoch key by id (epoch.FileStore
// implements it). Keys are found by the id a wrap names, never by trying.
type EpochKeys interface {
	ByID(id idkey.KeyID) (epoch.Key, bool)
}

// Opened is a verified envelope.
type Opened struct {
	Body       *thalmeshv1.Body
	BodyBytes  []byte
	SignerNode string
}

// RuleError names the receiver rule (envelope.proto) an envelope breaks.
type RuleError struct {
	Rule int
	Msg  string
}

func (e *RuleError) Error() string { return "receiver rule " + strconv.Itoa(e.Rule) + ": " + e.Msg }

func broke(rule int, msg string) error { return &RuleError{Rule: rule, Msg: msg} }

// Open runs receiver rules 1 and 3-6 of envelope.proto: schema, suite and
// key, signature by an enrolled unrevoked node, signer equals Body.node, and
// the header bound to the body. Rule 2 (subject scope), the destination
// check of rule 6 (against the subject) and rules 7-10 are the caller's,
// with thalmesh-messaging's rules packages. r must be the roster of
// header.scope.
func Open(env *thalmeshv1.Envelope, keys EpochKeys, r *roster.Roster) (*Opened, error) {
	h := env.GetHeader()
	if h.GetSchemaMajor() != 1 {
		return nil, broke(1, "schema_major is not 1")
	}
	if h.GetScope() != r.Scope() {
		return nil, broke(2, "header scope is not the roster's")
	}
	if err := checkInputs(env); err != nil {
		return nil, err
	}
	plain, err := decrypt(env, keys)
	if err != nil {
		return nil, err
	}
	var sb thalmeshv1.SignedBody
	err = proto.Unmarshal(plain, &sb)
	clear(plain)
	if err != nil {
		return nil, broke(3, "SignedBody does not parse")
	}
	signer, err := checkSignature(&sb, r)
	if err != nil {
		return nil, err
	}
	var body thalmeshv1.Body
	if proto.Unmarshal(sb.GetBody(), &body) != nil {
		return nil, broke(5, "Body does not parse")
	}
	if body.GetNode() != signer {
		return nil, broke(5, "signer is not Body.node")
	}
	if err := checkHeaderBinding(h, &body); err != nil {
		return nil, err
	}
	return &Opened{Body: &body, BodyBytes: sb.GetBody(), SignerNode: signer}, nil
}

// checkInputs applies the parts of rule 3 that need no crypto, before any
// is done: a known suite, a known size bucket, a valid scope token and
// envelope_id, and a 12-byte nonce.
func checkInputs(env *thalmeshv1.Envelope) error {
	p := env.GetPayload()
	switch {
	case p.GetSuite() != thalmeshv1.Suite_SUITE_HPKE_P256_SHA256_AES256GCM:
		return broke(3, "unknown suite")
	case BucketSize(env.GetHeader().GetSizeBucket()) == 0:
		return broke(3, "unknown size bucket")
	case len(p.GetNonce()) != 12:
		return broke(3, "nonce is not 12 bytes")
	}
	if _, err := HeaderAAD(env.GetHeader()); err != nil {
		return broke(3, err.Error())
	}
	return nil
}

// decrypt applies the rest of rule 3: a wrap for one of our keys that
// opens, a ciphertext that opens, and a plaintext of exactly the header's
// bucket size.
func decrypt(env *thalmeshv1.Envelope, keys EpochKeys) ([]byte, error) {
	p := env.GetPayload()
	aad, err := HeaderAAD(env.GetHeader())
	if err != nil {
		return nil, broke(3, err.Error())
	}
	for _, w := range p.GetRecipients() {
		id, ok := idkey.KeyIDFromBytes(w.GetEpochKeyId())
		if !ok {
			continue
		}
		k, ok := keys.ByID(id)
		if !ok {
			continue
		}
		return openWith(k, w, env.GetHeader(), aad, p)
	}
	return nil, broke(3, "no wrap for a key we hold")
}

func openWith(k epoch.Key, w *thalmeshv1.RecipientWrap, h *thalmeshv1.RoutingHeader, aad []byte, p *thalmeshv1.SealedPayload) ([]byte, error) {
	priv, err := k.HPKE()
	if err != nil {
		return nil, err
	}
	rcp, err := hpke.NewRecipient(w.GetEnc(), priv, hpke.HKDFSHA256(), hpke.AES256GCM(), sealcore.WrapInfo(h.GetScope(), w.GetEpochKeyId()))
	if err != nil {
		return nil, broke(3, "wrap does not open")
	}
	ck, err := rcp.Open(aad, w.GetWrappedKey())
	defer clear(ck)
	if err != nil || len(ck) != 32 {
		return nil, broke(3, "wrap does not open")
	}
	b, err := aes.NewCipher(ck)
	if err != nil {
		return nil, broke(3, "wrap does not open")
	}
	g, err := cipher.NewGCM(b)
	if err != nil {
		return nil, broke(3, "wrap does not open")
	}
	plain, err := g.Open(nil, p.GetNonce(), p.GetCiphertext(), aad)
	if err != nil {
		return nil, broke(3, "ciphertext does not open")
	}
	if len(plain) != BucketSize(h.GetSizeBucket()) {
		clear(plain)
		return nil, broke(3, "plaintext is not exactly its size bucket")
	}
	return plain, nil
}

// checkSignature applies rule 4 and returns the signer's node id.
func checkSignature(sb *thalmeshv1.SignedBody, r *roster.Roster) (string, error) {
	sig := sb.GetSignature()
	if sig.GetAlgorithm() != thalmeshv1.SignatureAlgorithm_SIGNATURE_ALGORITHM_ECDSA_P256_SHA256 {
		return "", broke(4, "unknown signature algorithm")
	}
	id, ok := idkey.KeyIDFromBytes(sig.GetKeyId())
	if !ok {
		return "", broke(4, "bad key id")
	}
	node, ok := r.ByKeyID(id)
	if !ok {
		return "", broke(4, "signer is not an enrolled, unrevoked node")
	}
	if !node.PublicKey.Verify(BodyContext, sb.GetBody(), sig.GetValue()) {
		return "", broke(4, "signature does not verify")
	}
	return node.Record.GetNodeId(), nil
}

// checkHeaderBinding applies the header half of rule 6.
func checkHeaderBinding(h *thalmeshv1.RoutingHeader, b *thalmeshv1.Body) error {
	switch {
	case !bytes.Equal(b.GetEnvelopeId(), h.GetEnvelopeId()):
		return broke(6, "envelope_id differs from the header's")
	case b.GetScope() != h.GetScope() || b.GetOnce() != h.GetOnce():
		return broke(6, "scope or once differs from the header's")
	}
	if exp, ok := HeaderExpiry(b.GetExpiresAtUnixMs()); !ok || exp != h.GetExpiresAtUnixMs() {
		return broke(6, "header expiry is not the body's rounded up to the minute")
	}
	return nil
}
