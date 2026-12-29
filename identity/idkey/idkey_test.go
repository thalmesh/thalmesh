package idkey

import (
	"bytes"
	"crypto/elliptic"
	"math/big"
	"path/filepath"
	"testing"
)

const ctx = "thalmesh.v1.Test"

func TestSignVerifyContextBound(t *testing.T) {
	k, err := GenerateKey()
	if err != nil {
		t.Fatal(err)
	}
	msg := []byte("record")
	sig, err := k.Sign(ctx, msg)
	if err != nil {
		t.Fatal(err)
	}
	if !k.PublicKey().Verify(ctx, msg, sig) {
		t.Fatal("verify failed")
	}
	if k.PublicKey().Verify("thalmesh.v1.Other", msg, sig) {
		t.Fatal("signature passed under another context")
	}
	other, _ := GenerateKey()
	if other.PublicKey().Verify(ctx, msg, sig) {
		t.Fatal("signature passed under another key")
	}
}

func TestLowSAndHighSAccepted(t *testing.T) {
	k, _ := GenerateKey()
	n := elliptic.P256().Params().N
	half := new(big.Int).Rsh(n, 1)
	for i := 0; i < 32; i++ {
		msg := []byte{byte(i)}
		sig, _ := k.Sign(ctx, msg)
		s := new(big.Int).SetBytes(sig[32:])
		if s.Cmp(half) > 0 {
			t.Fatal("high S emitted")
		}
		high := append([]byte(nil), sig...)
		new(big.Int).Sub(n, s).FillBytes(high[32:])
		if !k.PublicKey().Verify(ctx, msg, high) {
			t.Fatal("high-S form rejected")
		}
	}
}

func TestDeterministicAndKeyFile(t *testing.T) {
	k, _ := GenerateKey()
	path := filepath.Join(t.TempDir(), "keys", "s", "identity.key")
	if err := SaveIdentityKey(path, k); err != nil {
		t.Fatal(err)
	}
	k2, err := LoadIdentityKey(path)
	if err != nil {
		t.Fatal(err)
	}
	a, _ := k.Sign(ctx, []byte("m"))
	b, _ := k2.Sign(ctx, []byte("m"))
	if !bytes.Equal(a, b) {
		t.Fatal("RFC 6979 signatures differ after a key file round trip")
	}
}

func TestParseKeyIDRejectsUpperCase(t *testing.T) {
	if _, err := ParseKeyID("00112233445566778899AABBCCDDEEFF"); err == nil {
		t.Fatal("upper case accepted")
	}
	if _, err := ParseKeyID("00112233445566778899aabbccddeeff"); err != nil {
		t.Fatal(err)
	}
}

func TestParsePublicKeyRejectsOffCurve(t *testing.T) {
	bad := make([]byte, 65)
	bad[0] = 4
	if _, err := ParsePublicKey(bad); err == nil {
		t.Fatal("off-curve point accepted")
	}
}

func TestNormalizeSignature(t *testing.T) {
	k, _ := GenerateKey()
	sig, _ := k.Sign(ctx, []byte("m"))
	n := elliptic.P256().Params().N
	high := append([]byte(nil), sig...)
	new(big.Int).Sub(n, new(big.Int).SetBytes(sig[32:])).FillBytes(high[32:])
	got, err := NormalizeSignature(high)
	if err != nil || !bytes.Equal(got, sig) {
		t.Fatal("high S not normalised")
	}
	bad := [][]byte{sig[:63], append(sig, 0), make([]byte, 64)}
	overN := append([]byte(nil), sig...)
	n.FillBytes(overN[:32])
	bad = append(bad, overN)
	for i, b := range bad {
		if _, err := NormalizeSignature(b); err != ErrSignatureForm {
			t.Fatalf("case %d accepted", i)
		}
	}
}
