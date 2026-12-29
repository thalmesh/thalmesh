package main

import (
	"bytes"
	"encoding/hex"
	"math"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// dirBytes reads every file of a roster directory.
func dirBytes(t *testing.T, dir string) map[string][]byte {
	t.Helper()
	es, err := os.ReadDir(dir)
	if err != nil {
		t.Fatal(err)
	}
	out := map[string][]byte{}
	for _, e := range es {
		b, err := os.ReadFile(filepath.Join(dir, e.Name()))
		if err != nil {
			t.Fatal(err)
		}
		out[e.Name()] = b
	}
	return out
}

// init on a directory that holds a scope (here at version 2 with hub-a
// enrolled) is refused and writes nothing, also with an admin whose
// nats_user is hub-a's.
func TestInitRefusesAnExistingScope(t *testing.T) {
	h, root := enrolledHub(t)
	h.must("", "roster", "set-hubs", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"), "--hub", "hub-a")
	hub, _ := loadDir(t, h, root).Node("hub-a")
	before := dirBytes(t, h.path("roster"))
	pub := field(t, h.must("", "keygen", "--out", h.path("b.key")), "public_key")
	_, err := h.run("", "roster", "init", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", pub, "--nats-user", hub.Record.GetNatsUser())
	if err == nil || !strings.Contains(err.Error(), "already holds a scope record") {
		t.Fatalf("init over an existing scope: %v", err)
	}
	after := dirBytes(t, h.path("roster"))
	if len(after) != len(before) {
		t.Fatalf("the refused init changed the directory: %d files, was %d", len(after), len(before))
	}
	for k, b := range before {
		if !bytes.Equal(after[k], b) {
			t.Fatalf("the refused init changed %s", k)
		}
	}
}

// A first init whose admin would not be valid writes neither record.
func TestInitChecksScopeAndAdminTogether(t *testing.T) {
	h := &harness{t: t, dir: t.TempDir(), now: time.UnixMilli(1_800_000_000_000)}
	h.must("", "keygen", "--out", h.path("root.key"))
	_, err := h.run("", "roster", "init", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", field(t, h.must("", "keygen", "--out", h.path("a.key")), "public_key"), "--nats-user", "not-an-nkey")
	if err == nil {
		t.Fatal("init accepted a bad nats_user")
	}
	if snap, _ := (rosterdir.Dir{Path: h.path("roster")}).Snapshot(); len(snap.Keys) != 0 {
		t.Fatalf("the refused init wrote %v", snap.Keys)
	}
}

// An admin record the root did not sign does not pin issued_at.
func TestIssuedAtIgnoresUnsignedCopies(t *testing.T) {
	h, _ := setup(t)
	k, _ := idkey.LoadIdentityKey(h.path("admin.key"))
	id := k.PublicKey().KeyID()
	fake, _ := proto.Marshal(&thalmeshv1.AdminRecord{Scope: "scope-a", AdminPublicKey: k.PublicKey().Bytes(), KeyId: id[:],
		IssuedAtUnixMs: math.MaxInt64 - 1})
	sr := &thalmeshv1.SignedRecord{Type: thalmeshv1.RecordType_RECORD_TYPE_ADMIN, Record: fake,
		Signature: &thalmeshv1.Signature{KeyId: id[:], Value: make([]byte, 64)}}
	if err := (rosterdir.Dir{Path: h.path("roster")}).Put("conflict.unsigned", sr); err != nil {
		t.Fatal(err)
	}
	h.must("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", pubHexOf(t, h, "admin.key"), "--nats-user", natsUserFor("admin.key"), "--label", "re-issued")
	got, _ := rosterdir.Dir{Path: h.path("roster")}.Get(rosterdir.AdminKey(id))
	var a thalmeshv1.AdminRecord
	if proto.Unmarshal(got.GetRecord(), &a) != nil || a.GetIssuedAtUnixMs() > h.now.UnixMilli()+1 {
		t.Fatalf("issued_at %d follows an unsigned copy", a.GetIssuedAtUnixMs())
	}
}

// add-admin requires the admin's NATS user.
func TestAddAdminNeedsANATSUser(t *testing.T) {
	h, _ := setup(t)
	pub := field(t, h.must("", "keygen", "--out", h.path("b.key")), "public_key")
	_, err := h.run("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", pub)
	if err == nil || !strings.Contains(err.Error(), "nats-user") {
		t.Fatalf("add-admin without --nats-user: %v", err)
	}
}

func pubHexOf(t *testing.T, h *harness, file string) string {
	k, err := idkey.LoadIdentityKey(h.path(file))
	if err != nil {
		t.Fatal(err)
	}
	return hex.EncodeToString(k.PublicKey().Bytes())
}

// An admin record that names the root as signer but carries a junk
// signature does not pin issued_at either: the signature is checked, not
// only the key id.
func TestIssuedAtChecksTheRootSignature(t *testing.T) {
	h, _ := setup(t)
	k, _ := idkey.LoadIdentityKey(h.path("admin.key"))
	rootK, _ := idkey.LoadIdentityKey(h.path("root.key"))
	id, rootID := k.PublicKey().KeyID(), rootK.PublicKey().KeyID()
	fake, _ := proto.Marshal(&thalmeshv1.AdminRecord{Scope: "scope-a", AdminPublicKey: k.PublicKey().Bytes(), KeyId: id[:],
		IssuedAtUnixMs: math.MaxInt64 - 1})
	junk := bytes.Repeat([]byte{0x5a}, 64)
	sr := &thalmeshv1.SignedRecord{Type: thalmeshv1.RecordType_RECORD_TYPE_ADMIN, Record: fake,
		Signature: &thalmeshv1.Signature{KeyId: rootID[:], Value: junk}}
	if err := (rosterdir.Dir{Path: h.path("roster")}).Put("conflict.forged", sr); err != nil {
		t.Fatal(err)
	}
	h.must("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", pubHexOf(t, h, "admin.key"), "--nats-user", natsUserFor("admin.key"), "--label", "re-issued")
	got, _ := rosterdir.Dir{Path: h.path("roster")}.Get(rosterdir.AdminKey(id))
	var a thalmeshv1.AdminRecord
	if proto.Unmarshal(got.GetRecord(), &a) != nil || a.GetIssuedAtUnixMs() > h.now.UnixMilli()+1 {
		t.Fatalf("issued_at %d follows a record with a forged root signature", a.GetIssuedAtUnixMs())
	}
}

// init refuses a scope file that does not parse, and a scope record under
// any key name.
func TestInitRefusesUnreadableOrRenamedScope(t *testing.T) {
	for name, prepare := range map[string]func(h *harness){
		"unreadable scope file": func(h *harness) {
			if err := os.WriteFile(filepath.Join(h.path("roster"), "scope"), []byte("not a record"), 0o600); err != nil {
				t.Fatal(err)
			}
		},
		"scope record under another key": func(h *harness) {
			d := rosterdir.Dir{Path: h.path("roster")}
			sr, err := d.Get(rosterdir.ScopeKey())
			if err != nil {
				t.Fatal(err)
			}
			if err := d.Put("conflict.moved", sr); err != nil {
				t.Fatal(err)
			}
			if err := os.Remove(filepath.Join(h.path("roster"), "scope")); err != nil {
				t.Fatal(err)
			}
		},
	} {
		t.Run(name, func(t *testing.T) {
			h, _ := setup(t)
			prepare(h)
			before := dirBytes(t, h.path("roster"))
			_, err := h.run("", "roster", "init", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
				"--admin-pub", field(t, h.must("", "keygen", "--out", h.path("b.key")), "public_key"), "--nats-user", natsUserFor("b.key"))
			if err == nil || !strings.Contains(err.Error(), "already holds a scope record") {
				t.Fatalf("init: %v", err)
			}
			if after := dirBytes(t, h.path("roster")); len(after) != len(before) {
				t.Fatal("the refused init changed the directory")
			}
		})
	}
}

// A first init whose admin would make a stored node invalid (its nats_user
// is the node's) writes neither record: the evaluation refuses it.
func TestInitRefusesAnAdminTakingANodesNATSUser(t *testing.T) {
	h, root := enrolledHub(t)
	hub, _ := loadDir(t, h, root).Node("hub-a")
	d := rosterdir.Dir{Path: h.path("roster")}
	sr, _ := d.Get(rosterdir.NodeKey("hub-a"))
	fresh := h.path("fresh")
	if err := os.MkdirAll(fresh, 0o700); err != nil {
		t.Fatal(err)
	}
	if err := (rosterdir.Dir{Path: fresh}).Put(rosterdir.NodeKey("hub-a"), sr); err != nil {
		t.Fatal(err)
	}
	ar, _ := d.Get(rosterdir.AdminKey(idOf(t, h, "admin.key")))
	if err := (rosterdir.Dir{Path: fresh}).Put(rosterdir.AdminKey(idOf(t, h, "admin.key")), ar); err != nil {
		t.Fatal(err)
	}
	before := dirBytes(t, fresh)
	_, err := h.run("", "roster", "init", "--dir", fresh, "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", field(t, h.must("", "keygen", "--out", h.path("b.key")), "public_key"),
		"--nats-user", hub.Record.GetNatsUser(), "--hub", "hub-a")
	if err == nil || !strings.Contains(err.Error(), "hub-a") {
		t.Fatalf("init took hub-a's nats_user: %v", err)
	}
	if after := dirBytes(t, fresh); len(after) != len(before) {
		t.Fatal("the refused init changed the directory")
	}
}
