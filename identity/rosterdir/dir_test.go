package rosterdir

import (
	"testing"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// The hash suffix is 32 hex digits, the first 16 bytes of sha256 (contracts 1.5).
func TestRevokedKeySuffixIs32HexDigits(t *testing.T) {
	var id idkey.KeyID
	k := RevokedKey(id, id, []byte("record"))
	if suffix := k[len(RevokedPrefix(id, id)):]; len(suffix) != 32 {
		t.Fatalf("suffix %q has %d hex digits, want 32", suffix, len(suffix))
	}
}
