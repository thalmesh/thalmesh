package main

import (
	"encoding/hex"
	"encoding/pem"
	"os"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh/identity/internal/vectors"
)

// The certificates every language must decide alike as a hub CA.
func TestCheckCAPEMVectors(t *testing.T) {
	for _, c := range vectors.HubCAVectors().Cases {
		der, err := hex.DecodeString(c.DER)
		if err != nil {
			t.Fatal(err)
		}
		err = checkCAPEM(pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: der}))
		if (err == nil) != c.Accept {
			t.Errorf("%s: err %v, want accept=%v", c.Name, err, c.Accept)
		}
	}
}

func TestCheckCAPEM(t *testing.T) {
	dir := t.TempDir()
	ca, leaf, key := testCA(t, dir, "x")
	read := func(p string) string {
		b, err := os.ReadFile(p)
		if err != nil {
			t.Fatal(err)
		}
		return string(b)
	}
	caPEM := read(ca)
	cases := []struct {
		name, in string
		ok       bool
	}{
		{"one CA", caPEM, true},
		{"two CAs and trailing space", caPEM + caPEM + " \n\n", true},
		{"empty", "", false},
		{"no block", "not pem at all", false},
		{"private key", read(key), false},
		{"leaf cert", read(leaf), false},
		{"CA then a leaf", caPEM + read(leaf), false},
		{"CA then garbage", caPEM + "garbage", false},
		{"junk then CA", "junk\n" + caPEM, false},
		{"CA junk CA", caPEM + "junk\n" + caPEM, false},
		{"CA then junk line", caPEM + "junk\n", false},
		{"whitespace between CAs", caPEM + "\n \n" + caPEM, true},
		{"CRLF line ends", strings.ReplaceAll(caPEM, "\n", "\r\n"), true},
		{"bogus BEGIN then CA", "-----BEGIN junk\npayload\n" + caPEM, false},
		{"CA, bogus BEGIN, CA", caPEM + "-----BEGIN x\nHELLO\n" + caPEM, false},
		{"header on a CERTIFICATE block", strings.Replace(caPEM, "-----BEGIN CERTIFICATE-----\n", "-----BEGIN CERTIFICATE-----\nProc-Type: 4,ENCRYPTED\n\n", 1), false},
		{"spaces before BEGIN", "  " + caPEM, false},
		{"every line indented", "  " + strings.ReplaceAll(strings.TrimRight(caPEM, "\n"), "\n", "\n  ") + "\n", false},
		{"base64 on the BEGIN line", strings.Replace(caPEM, "-----BEGIN CERTIFICATE-----\n", "-----BEGIN CERTIFICATE-----AAAA\n", 1), false},
	}
	for _, c := range cases {
		err := checkCAPEM([]byte(c.in))
		if (err == nil) != c.ok {
			t.Errorf("%s: err %v, want ok=%v", c.name, err, c.ok)
		}
	}
	if err := checkCAPEM([]byte(read(key))); err == nil || !strings.Contains(err.Error(), "not CERTIFICATE") {
		t.Errorf("key error: %v", err)
	}
}
