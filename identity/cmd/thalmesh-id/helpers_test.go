package main

import (
	"crypto/sha512"
	"encoding/base32"
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

func loadDir(t *testing.T, h *harness, root string) *roster.Roster {
	t.Helper()
	rk, _ := rootKey("scope-a", root)
	r, _, _, err := rosterdir.Dir{Path: h.path("roster")}.Load(rk, h.now.UnixMilli())
	if err != nil {
		t.Fatal(err)
	}
	return r
}

func idOf(t *testing.T, h *harness, f string) idkey.KeyID {
	id, _ := idkey.ParseKeyID(keyIDOf(t, h, f))
	return id
}

func addAdmin(t *testing.T, h *harness, file string) { addAdminIn(t, h, file, h.path("roster")) }

func addAdminIn(t *testing.T, h *harness, file, dir string) {
	pub := field(t, h.must("", "keygen", "--out", h.path(file)), "public_key")
	h.must("", "roster", "add-admin", "--dir", dir, "--scope", "scope-a", "--root-key", h.path("root.key"), "--admin-pub", pub,
		"--nats-user", natsUserFor(file))
}

// natsUserFor is a valid user nkey string unique to a key file name.
func natsUserFor(file string) string {
	h := sha512.Sum512([]byte(file))
	return "U" + base32.StdEncoding.EncodeToString(h[:])[:55]
}

func (h *harness) harnessNow() time.Time { return h.now }

func copyDir(t *testing.T, from, to string) {
	t.Helper()
	if err := os.MkdirAll(to, 0o755); err != nil {
		t.Fatal(err)
	}
	es, err := os.ReadDir(from)
	if err != nil {
		t.Fatal(err)
	}
	for _, e := range es {
		b, err := os.ReadFile(filepath.Join(from, e.Name()))
		if err != nil {
			t.Fatal(err)
		}
		if err := os.WriteFile(filepath.Join(to, e.Name()), b, 0o600); err != nil {
			t.Fatal(err)
		}
	}
}

// union is what the hubs hold when each directory's records reach them.
func union(t *testing.T, dirs ...string) []*thalmeshv1.SignedRecord {
	t.Helper()
	var all []*thalmeshv1.SignedRecord
	for _, d := range dirs {
		s, err := rosterdir.Dir{Path: d}.Snapshot()
		if err != nil {
			t.Fatal(err)
		}
		all = append(all, s.Records...)
	}
	return all
}
