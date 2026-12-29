package main

import (
	"os"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/pairing"
)

// A bundle the admin signed with a non-CA hub_ca_pem, bypassing the approve
// check, is refused by the device, which writes nothing.
func TestJoinRefusesSignedNonCABundle(t *testing.T) {
	h, root := setupHub(t)
	_, leaf, _ := testCA(t, h.dir, "hub")
	leafPEM, _ := os.ReadFile(leaf)
	state, bundle, err := h.pairToBundle(root, "node-b")
	if err != nil {
		t.Fatal(err)
	}
	admin, err := idkey.LoadIdentityKey(h.path("admin.key"))
	if err != nil {
		t.Fatal(err)
	}
	rk, err := rootKey("scope-a", root)
	if err != nil {
		t.Fatal(err)
	}
	_, b := parseBundle(t, bundle)
	recs := append([]*thalmeshv1.SignedRecord{b.GetScopeRecord()}, b.GetAdminRecords()...)
	recs = append(recs, b.GetHubRecords()...)
	signed, err := pairing.Bundle(admin, rk.PublicKey, b.GetNodeRecord(), recs, "", leafPEM)
	if err != nil {
		t.Fatal(err)
	}
	out, _ := proto.Marshal(signed)
	if _, err := h.complete(state, text(out)); err == nil || !strings.Contains(err.Error(), "not a CA") {
		t.Fatalf("non-CA bundle: err %v", err)
	}
	for _, f := range []string{"scope-a.ca.pem", "scope-a.json"} {
		if _, err := os.Stat(state + "/scopes/" + f); err == nil {
			t.Fatalf("%s written for a refused bundle", f)
		}
	}
}

// A CA file left by an earlier pairing does not outlive a bundle without one.
func TestJoinRemovesStaleCAFile(t *testing.T) {
	h, root := setupHub(t)
	state, bundle, err := h.pairToBundle(root, "node-b")
	if err != nil {
		t.Fatal(err)
	}
	stale := state + "/scopes/scope-a.ca.pem"
	if err := os.MkdirAll(state+"/scopes", 0o700); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(stale, []byte("old"), 0o600); err != nil {
		t.Fatal(err)
	}
	if _, err := h.complete(state, bundle); err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(stale); err == nil {
		t.Fatal("stale CA file kept")
	}
}
