package vectors

import (
	"crypto/elliptic"
	"math/big"
)

// KeysFile is testdata/keys/keys.json.
type KeysFile struct {
	Description string          `json:"description"`
	Signing     []SigningKey    `json:"signing"`
	Epoch       []EpochKeyVec   `json:"epoch"`
	Signatures  []SignatureCase `json:"signatures"`
}

// SigningKey is a P-256 signing key and its identity key id.
type SigningKey struct {
	Name          string `json:"name"`
	PrivateScalar string `json:"private_scalar"`
	PublicKey     string `json:"public_key"`
	KeyID         string `json:"key_id"`
}

// EpochKeyVec is an epoch key and its epoch_key_id.
type EpochKeyVec struct {
	PrivateScalar string `json:"private_scalar"`
	PublicKey     string `json:"public_key"`
	EpochKeyID    string `json:"epoch_key_id"`
}

// SignatureCase is one verification: does signature verify over
// context || 0x00 || message under public_key?
type SignatureCase struct {
	Name      string `json:"name"`
	PublicKey string `json:"public_key"`
	Context   string `json:"context"`
	Message   string `json:"message"`
	Signature string `json:"signature"`
	Valid     bool   `json:"valid"`
}

// KeysVectors builds the keys file.
func KeysVectors() KeysFile {
	f := KeysFile{Description: "Key ids (contracts 1.2) and context-bound ECDSA P-256 signatures, r||s. All hex."}
	for _, name := range []string{"root", "admin-1", "node-a"} {
		k := Key(name)
		raw, _ := k.Bytes()
		f.Signing = append(f.Signing, SigningKey{
			Name: name, PrivateScalar: Hex(raw), PublicKey: Hex(k.PublicKey().Bytes()), KeyID: k.PublicKey().KeyID().String(),
		})
	}
	for _, name := range []string{"node-a-1", "node-b-1"} {
		e := EpochKey(name, 0)
		f.Epoch = append(f.Epoch, EpochKeyVec{
			PrivateScalar: Hex(scalar("epoch " + name)), PublicKey: Hex(e.PublicKey()), EpochKeyID: e.ID.String(),
		})
	}
	k := Key("node-a")
	msg := []byte("a body")
	sig, _ := k.Sign("thalmesh.v1.SignedBody", msg)
	high := highSBytes(sig)
	pub := Hex(k.PublicKey().Bytes())
	f.Signatures = []SignatureCase{
		{"low S (as signers emit)", pub, "thalmesh.v1.SignedBody", Hex(msg), Hex(sig), true},
		{"high S (verifiers accept)", pub, "thalmesh.v1.SignedBody", Hex(msg), Hex(high), true},
		{"other context", pub, "thalmesh.v1.RosterRecord", Hex(msg), Hex(sig), false},
		{"other message", pub, "thalmesh.v1.SignedBody", Hex([]byte("a bodY")), Hex(sig), false},
		{"other key", Hex(Key("root").PublicKey().Bytes()), "thalmesh.v1.SignedBody", Hex(msg), Hex(sig), false},
	}
	return f
}

// highSBytes returns sig with s replaced by n - s.
func highSBytes(sig []byte) []byte {
	out := append([]byte(nil), sig...)
	s := new(big.Int).SetBytes(out[32:])
	new(big.Int).Sub(elliptic.P256().Params().N, s).FillBytes(out[32:])
	return out
}
