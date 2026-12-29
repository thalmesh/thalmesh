package idkey

import (
	"crypto"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"encoding/asn1"
	"errors"
	"math/big"
)

// SignatureLen is the length of an r||s signature on P-256.
const SignatureLen = 64

// PublicKey is a P-256 identity public key.
type PublicKey struct {
	key *ecdsa.PublicKey
	raw []byte
}

// ParsePublicKey parses a 65-byte SEC1 uncompressed point and checks that it
// lies on P-256.
func ParsePublicKey(sec1 []byte) (PublicKey, error) {
	k, err := ecdsa.ParseUncompressedPublicKey(elliptic.P256(), sec1)
	if err != nil {
		return PublicKey{}, err
	}
	return PublicKey{key: k, raw: append([]byte(nil), sec1...)}, nil
}

// Bytes returns the SEC1 uncompressed form.
func (p PublicKey) Bytes() []byte { return append([]byte(nil), p.raw...) }

// KeyID returns IdentityKeyID of the key.
func (p PublicKey) KeyID() KeyID { return IdentityKeyID(p.raw) }

// SignatureInput is context || 0x00 || msg.
func SignatureInput(context string, msg []byte) []byte {
	in := make([]byte, 0, len(context)+1+len(msg))
	in = append(in, context...)
	in = append(in, 0)
	return append(in, msg...)
}

// Verify checks a 64-byte r||s signature over SignatureInput(context, msg).
func (p PublicKey) Verify(context string, msg, sig []byte) bool {
	if p.key == nil || len(sig) != SignatureLen {
		return false
	}
	digest := sha256.Sum256(SignatureInput(context, msg))
	r := new(big.Int).SetBytes(sig[:32])
	s := new(big.Int).SetBytes(sig[32:])
	return ecdsa.Verify(p.key, digest[:], r, s)
}

// Signer signs with an identity key. The phone's key lives in the Secure
// Enclave, so signing is behind an interface; PrivateKey is the software
// implementation.
type Signer interface {
	PublicKey() PublicKey
	// Sign returns a 64-byte r||s signature over SignatureInput(context, msg).
	Sign(context string, msg []byte) ([]byte, error)
}

// PrivateKey is a software identity key.
type PrivateKey struct {
	key *ecdsa.PrivateKey
	pub PublicKey
}

// GenerateKey makes a new identity key.
func GenerateKey() (*PrivateKey, error) {
	k, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		return nil, err
	}
	return fromECDSA(k)
}

// ParsePrivateKey parses a 32-byte big-endian scalar.
func ParsePrivateKey(raw []byte) (*PrivateKey, error) {
	k, err := ecdsa.ParseRawPrivateKey(elliptic.P256(), raw)
	if err != nil {
		return nil, err
	}
	return fromECDSA(k)
}

func fromECDSA(k *ecdsa.PrivateKey) (*PrivateKey, error) {
	raw, err := k.PublicKey.Bytes()
	if err != nil {
		return nil, err
	}
	pub, err := ParsePublicKey(raw)
	if err != nil {
		return nil, err
	}
	return &PrivateKey{key: k, pub: pub}, nil
}

// Bytes returns the 32-byte scalar, for storage in the device's key store.
func (k *PrivateKey) Bytes() ([]byte, error) { return k.key.Bytes() }

// PublicKey returns the public half.
func (k *PrivateKey) PublicKey() PublicKey { return k.pub }

// Sign signs deterministically (RFC 6979), so vectors are reproducible, and
// returns the low-S form.
func (k *PrivateKey) Sign(context string, msg []byte) ([]byte, error) {
	digest := sha256.Sum256(SignatureInput(context, msg))
	der, err := k.key.Sign(nil, digest[:], crypto.SHA256)
	if err != nil {
		return nil, err
	}
	var rs struct{ R, S *big.Int }
	if rest, err := asn1.Unmarshal(der, &rs); err != nil || len(rest) != 0 {
		return nil, errors.New("idkey: bad signature encoding")
	}
	sig := make([]byte, SignatureLen)
	rs.R.FillBytes(sig[:32])
	rs.S.FillBytes(sig[32:])
	return NormalizeSignature(sig)
}

// privateScalar extracts the 32-byte scalar of a parsed PKCS#8 P-256 key.
func privateScalar(k any) ([]byte, error) {
	ek, ok := k.(*ecdsa.PrivateKey)
	if !ok || ek.Curve != elliptic.P256() {
		return nil, errors.New("idkey: not a P-256 ECDSA key")
	}
	return ek.Bytes()
}

// ErrSignatureForm reports a signer output that is not a 64-byte r||s with
// r and s in [1, n-1].
var ErrSignatureForm = errors.New("idkey: signature is not 64 bytes r||s in range")

// NormalizeSignature checks a signer's output and returns its low-S form
// (contracts 1.6): of s and n-s, the smaller. Every place that signs with a
// Signer calls it, because a Signer may be a Secure Enclave or another
// platform key that returns high S about half the time.
func NormalizeSignature(sig []byte) ([]byte, error) {
	if len(sig) != SignatureLen {
		return nil, ErrSignatureForm
	}
	n := elliptic.P256().Params().N
	r := new(big.Int).SetBytes(sig[:32])
	s := new(big.Int).SetBytes(sig[32:])
	if r.Sign() == 0 || s.Sign() == 0 || r.Cmp(n) >= 0 || s.Cmp(n) >= 0 {
		return nil, ErrSignatureForm
	}
	if s.Cmp(new(big.Int).Rsh(n, 1)) > 0 {
		s.Sub(n, s)
	}
	out := make([]byte, SignatureLen)
	r.FillBytes(out[:32])
	s.FillBytes(out[32:])
	return out, nil
}

// SignNormalized signs with s and returns the checked low-S signature.
func SignNormalized(s Signer, context string, msg []byte) ([]byte, error) {
	sig, err := s.Sign(context, msg)
	if err != nil {
		return nil, err
	}
	return NormalizeSignature(sig)
}
