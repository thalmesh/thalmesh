package main

import (
	"bytes"
	"os"
	"strings"
	"testing"
)

// A file that does not parse may be the scope record or a revocation: nothing is decided from what is left.
func TestNothingIsDecidedAroundAnUnreadableScopeOrRevocation(t *testing.T) {
	for _, name := range []string{"scope", "revoked.damaged"} {
		t.Run(name, func(t *testing.T) {
			h, root := enrolledHub(t)
			damaged := []byte{0xff, 0xff, 0xff}
			if err := os.WriteFile(h.path("roster/"+name), damaged, 0o644); err != nil {
				t.Fatal(err)
			}
			before := dirBytes(t, h.path("roster"))

			_, err := h.run("", "roster", "set-hubs", "--dir", h.path("roster"), "--scope", "scope-a",
				"--root-key", h.path("root.key"), "--hub", "hub-a")
			if err == nil || !strings.Contains(err.Error(), name) {
				t.Errorf("set-hubs: %v", err)
			}
			if _, err := claimAs(h, root, "admin.key", "--scheduler", "dispatcher"); err == nil || !strings.Contains(err.Error(), name) {
				t.Errorf("claim: %v", err)
			}
			if _, err := h.pair(root, "node-b", "y"); err == nil || !strings.Contains(err.Error(), name) {
				t.Errorf("pair: %v", err)
			}
			_, err = h.run("", "roster", "revoke", "--offline-i-know", "--dir", h.path("roster"), "--scope", "scope-a",
				"--root-pub", root, "--signer-key", h.path("root.key"), "--admin", keyIDOf(t, h, "admin.key"), "--drop-all-nodes")
			if err == nil || !strings.Contains(err.Error(), name) {
				t.Errorf("revoke --admin: %v", err)
			}
			after := dirBytes(t, h.path("roster"))
			if len(after) != len(before) || !bytes.Equal(after[name], damaged) {
				t.Errorf("the refused commands changed the directory: %d files, were %d", len(after), len(before))
			}
		})
	}
}
