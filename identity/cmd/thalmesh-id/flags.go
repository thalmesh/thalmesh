package main

import (
	"encoding/base64"
	"encoding/hex"
	"errors"
	"flag"
	"fmt"
	"io"
	"strings"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// multi is a repeatable string flag.
type multi []string

func (m *multi) String() string     { return strings.Join(*m, ",") }
func (m *multi) Set(v string) error { *m = append(*m, v); return nil }

// newFlags makes a flag set that reports errors instead of exiting.
func newFlags(name string) *flag.FlagSet {
	fs := flag.NewFlagSet(name, flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	return fs
}

// need fails when any of the named flag values is empty.
func need(values map[string]string) error {
	for name, v := range values {
		if v == "" {
			return fmt.Errorf("--%s is required", name)
		}
	}
	return nil
}

// text encodes bytes for copying between devices: base64url, no padding.
func text(b []byte) string { return base64.RawURLEncoding.EncodeToString(b) }

// untext decodes text, also tolerating padding and surrounding spaces.
func untext(s string) ([]byte, error) {
	return base64.RawURLEncoding.DecodeString(strings.TrimRight(strings.TrimSpace(s), "="))
}

// rootKey parses --scope and --root-pub (hex SEC1) into a trust anchor.
func rootKey(scope, pubHex string) (roster.RootKey, error) {
	if !roster.ValidScope(scope) {
		return roster.RootKey{}, errors.New("bad --scope")
	}
	raw, err := hex.DecodeString(pubHex)
	if err != nil {
		return roster.RootKey{}, errors.New("--root-pub: not hex")
	}
	pub, err := idkey.ParsePublicKey(raw)
	if err != nil {
		return roster.RootKey{}, fmt.Errorf("--root-pub: %w", err)
	}
	return roster.RootKey{Scope: scope, PublicKey: pub}, nil
}
