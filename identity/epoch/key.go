// Package epoch manages a device's own epoch keys (contracts 1.3, SPEC.md
// section 4): HPKE DHKEM(P-256) key pairs generated fresh from a CSPRNG at
// each rotation, written to disk before they are published, published as
// signed EpochKeyRecords, and deleted 8 days after their successor was
// published.
package epoch

import (
	"crypto/ecdh"
	"crypto/ecdsa"
	"crypto/hpke"
	"crypto/rand"
	"crypto/x509"
	"errors"
	"time"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// Retention is how long a key is kept after its successor was published:
// 7 days of mail plus a day.
const Retention = 8 * 24 * time.Hour

// Rotation intervals of contracts 1.3.
const (
	NodeInterval = 24 * time.Hour
	AppInterval  = 6 * time.Hour
)

// Key is one of the device's own epoch keys.
type Key struct {
	ID              idkey.KeyID
	Private         *ecdh.PrivateKey
	CreatedAtUnixMs int64
	// SupersededAtUnixMs is when this key's successor was published, 0
	// while it is the newest. Deletion counts from here (contracts 1.3).
	SupersededAtUnixMs int64
}

// KEM is the HPKE KEM of SUITE_HPKE_P256_SHA256_AES256GCM.
func KEM() hpke.KEM { return hpke.DHKEM(ecdh.P256()) }

// KeyID returns the epoch_key_id of a SEC1 public key.
func KeyID(pub []byte) idkey.KeyID { return idkey.DeriveKeyID(idkey.EpochKeyIDContext, pub) }

// Generate makes a fresh key from the CSPRNG. Epoch keys are never derived
// from a long-lived secret: that would undo the forward secrecy.
func Generate(nowUnixMs int64) (Key, error) {
	priv, err := ecdh.P256().GenerateKey(rand.Reader)
	if err != nil {
		return Key{}, err
	}
	return newKey(priv, nowUnixMs), nil
}

// FromScalar rebuilds a key from its 32-byte private scalar (test vectors,
// and key files of other languages).
func FromScalar(scalar []byte, createdAtUnixMs int64) (Key, error) {
	priv, err := ecdh.P256().NewPrivateKey(scalar)
	if err != nil {
		return Key{}, err
	}
	return newKey(priv, createdAtUnixMs), nil
}

func newKey(priv *ecdh.PrivateKey, created int64) Key {
	return Key{ID: KeyID(priv.PublicKey().Bytes()), Private: priv, CreatedAtUnixMs: created}
}

// PublicKey returns the SEC1 public key.
func (k Key) PublicKey() []byte { return k.Private.PublicKey().Bytes() }

// HPKE returns the key as an HPKE private key, for opening wraps.
func (k Key) HPKE() (hpke.PrivateKey, error) { return hpke.NewDHKEMPrivateKey(k.Private) }

// PKCS8 encodes the private key for its key file.
func (k Key) PKCS8() ([]byte, error) { return x509.MarshalPKCS8PrivateKey(k.Private) }

// keyFromPKCS8 parses a key file's DER.
func keyFromPKCS8(der []byte, created int64) (Key, error) {
	parsed, err := x509.ParsePKCS8PrivateKey(der)
	if err != nil {
		return Key{}, err
	}
	var priv *ecdh.PrivateKey
	switch p := parsed.(type) {
	case *ecdh.PrivateKey:
		priv = p
	case *ecdsa.PrivateKey:
		if priv, err = p.ECDH(); err != nil {
			return Key{}, err
		}
	}
	// Only P-256: a P-384 or X25519 key file is refused, not used.
	if priv == nil || priv.Curve() != ecdh.P256() {
		return Key{}, errors.New("epoch: key file is not a P-256 key")
	}
	return newKey(priv, created), nil
}
