package sealcore

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/ecdh"
	"crypto/hkdf"
	"crypto/sha256"
	"encoding/binary"
)

// RFC 9180 base mode, single shot, for suite DHKEM(P-256, HKDF-SHA256) /
// HKDF-SHA256 / AES-256-GCM, sender side only. It is written out (about 60
// lines) instead of calling crypto/hpke because the ephemeral key must be an
// input: the shared vectors require C# and Swift to produce byte-identical
// envelopes from the same randoms, and neither Go's crypto/hpke nor CryptoKit
// lets the caller choose the ephemeral key. The receiver side uses
// crypto/hpke, and the tests open this sender's output with it.

var (
	kemSuite  = []byte{'K', 'E', 'M', 0x00, 0x10}
	hpkeSuite = []byte{'H', 'P', 'K', 'E', 0x00, 0x10, 0x00, 0x01, 0x00, 0x02}
)

func labeledExtract(suite, salt []byte, label string, ikm []byte) []byte {
	in := append(append(append([]byte("HPKE-v1"), suite...), label...), ikm...)
	prk, err := hkdf.Extract(sha256.New, in, salt)
	if err != nil {
		panic(err) // HKDF-Extract with SHA-256 cannot fail
	}
	return prk
}

func labeledExpand(suite, prk []byte, label string, info []byte, n int) []byte {
	in := binary.BigEndian.AppendUint16(nil, uint16(n))
	in = append(append(append(append(in, "HPKE-v1"...), suite...), label...), info...)
	out, err := hkdf.Expand(sha256.New, prk, string(in), n)
	if err != nil {
		panic(err) // n is at most 32 here
	}
	return out
}

// hpkeSeal encapsulates to pkR with the ephemeral key skE and seals pt
// with aad under the derived key (sequence number 0). It returns enc and
// the ciphertext.
func hpkeSeal(pkR *ecdh.PublicKey, skE *ecdh.PrivateKey, info, aad, pt []byte) (enc, ct []byte, err error) {
	dh, err := skE.ECDH(pkR)
	if err != nil {
		return nil, nil, err
	}
	enc = skE.PublicKey().Bytes()
	kemContext := append(append([]byte(nil), enc...), pkR.Bytes()...)
	eaePRK := labeledExtract(kemSuite, nil, "eae_prk", dh)
	shared := labeledExpand(kemSuite, eaePRK, "shared_secret", kemContext, 32)

	pskIDHash := labeledExtract(hpkeSuite, nil, "psk_id_hash", nil)
	infoHash := labeledExtract(hpkeSuite, nil, "info_hash", info)
	ctx := append(append([]byte{0x00}, pskIDHash...), infoHash...) // mode_base
	secret := labeledExtract(hpkeSuite, shared, "secret", nil)
	key := labeledExpand(hpkeSuite, secret, "key", ctx, 32)
	nonce := labeledExpand(hpkeSuite, secret, "base_nonce", ctx, 12)

	defer func() {
		for _, b := range [][]byte{dh, eaePRK, shared, secret, key, nonce} {
			clear(b)
		}
	}()
	g, err := newGCM(key)
	if err != nil {
		return nil, nil, err
	}
	return enc, g.Seal(nil, nonce, pt, aad), nil
}

func newGCM(key []byte) (cipher.AEAD, error) {
	b, err := aes.NewCipher(key)
	if err != nil {
		return nil, err
	}
	return cipher.NewGCM(b)
}
