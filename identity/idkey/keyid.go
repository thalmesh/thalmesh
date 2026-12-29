// Package idkey holds the signing-key primitives shared by every record and
// envelope: P-256 public keys in SEC1 form, key ids, and context-bound ECDSA
// signatures (SPEC.md section 2).
package idkey

import (
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
)

// KeyIDLen is the length of every key id in bytes.
const KeyIDLen = 16

// Contexts of key-id derivation (contracts 1.2).
const (
	IdentityKeyIDContext = "thalmesh.v1.identity-key-id"
	EpochKeyIDContext    = "thalmesh.v1.epoch-key-id"
)

// KeyID names a public key. It is written as 32 lowercase hex characters.
type KeyID [KeyIDLen]byte

// KeyIDFromBytes converts a 16-byte wire key id.
func KeyIDFromBytes(b []byte) (KeyID, bool) {
	var id KeyID
	if len(b) != KeyIDLen {
		return id, false
	}
	copy(id[:], b)
	return id, true
}

// DeriveKeyID returns SHA-256(context || 0x00 || pub)[0:16].
func DeriveKeyID(context string, pub []byte) KeyID {
	h := sha256.New()
	h.Write([]byte(context))
	h.Write([]byte{0})
	h.Write(pub)
	var id KeyID
	copy(id[:], h.Sum(nil))
	return id
}

// IdentityKeyID is the key id of a SEC1-encoded signing public key: the
// scope root, an admin key or an identity key.
func IdentityKeyID(pub []byte) KeyID { return DeriveKeyID(IdentityKeyIDContext, pub) }

// String returns the lowercase hex form.
func (k KeyID) String() string { return hex.EncodeToString(k[:]) }

// ParseKeyID parses the 32-character lowercase hex form. Upper case is
// refused, so every key id has exactly one written form.
func ParseKeyID(s string) (KeyID, error) {
	var id KeyID
	if len(s) != 2*KeyIDLen {
		return id, fmt.Errorf("key id %q: want %d hex characters", s, 2*KeyIDLen)
	}
	for _, c := range s {
		if !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f') {
			return id, errors.New("key id: not lowercase hex")
		}
	}
	_, err := hex.Decode(id[:], []byte(s))
	return id, err
}

// MarshalText writes the hex form, so a KeyID is a JSON string.
func (k KeyID) MarshalText() ([]byte, error) { return []byte(k.String()), nil }

// UnmarshalText parses the hex form.
func (k *KeyID) UnmarshalText(b []byte) error {
	id, err := ParseKeyID(string(b))
	if err != nil {
		return err
	}
	*k = id
	return nil
}
