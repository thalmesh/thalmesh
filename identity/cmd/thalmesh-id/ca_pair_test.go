package main

import (
	"encoding/json"
	"errors"
	"os"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/pairing"
)

// pairToBundle runs a pairing up to the approver's bundle and returns the
// device's state dir and the bundle text, without completing it.
func (h *harness) pairToBundle(root, node string, extra ...string) (string, string, error) {
	state := h.path("dev-" + node)
	c := field(h.t, h.must("", "pair", "join", "--state", state, "--scope", "scope-a", "--node", node), "commitment")
	approver := []string{"--state", h.path("approver"), "--scope", "scope-a", "--root-pub", root, "--admin-key", h.path("admin.key")}
	ch := field(h.t, h.must("", append([]string{"pair", "approve", "begin", "--commitment", c}, approver...)...), "challenge")
	rev := h.must("", "pair", "join", "--state", state, "--scope", "scope-a", "--challenge", ch)
	args := append([]string{"pair", "approve", "finish", "--dir", h.path("roster"), "--request", field(h.t, rev, "request")}, approver...)
	out, err := h.run("y\n", append(args, extra...)...)
	if err != nil {
		return state, "", err
	}
	return state, field(h.t, out, "bundle"), nil
}

func (h *harness) complete(state, bundle string) (string, error) {
	return h.run("", "pair", "join", "--state", state, "--scope", "scope-a", "--complete", bundle)
}

func readScope(t *testing.T, state string) map[string]any {
	t.Helper()
	b, err := os.ReadFile(scopeConfigPath(state, "scope-a"))
	if err != nil {
		t.Fatal(err)
	}
	var m map[string]any
	if err := json.Unmarshal(b, &m); err != nil {
		t.Fatal(err)
	}
	return m
}

// setupHub enrols hub-a, which every bundle needs.
func setupHub(t *testing.T) (*harness, string) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	return h, root
}

func TestJoinWritesBundleCA(t *testing.T) {
	h, root := setupHub(t)
	ca, _, _ := testCA(t, h.dir, "hub")
	want, _ := os.ReadFile(ca)
	state, bundle, err := h.pairToBundle(root, "node-b", "--ca", ca)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := h.complete(state, bundle); err != nil {
		t.Fatal(err)
	}
	p := state + "/scopes/scope-a.ca.pem"
	got, err := os.ReadFile(p)
	if err != nil || string(got) != string(want) {
		t.Fatalf("ca file: %v, same bytes %v", err, string(got) == string(want))
	}
	if st, _ := os.Stat(p); st.Mode().Perm() != 0o600 {
		t.Fatalf("mode %v", st.Mode().Perm())
	}
	if v := readScope(t, state)["ca_file"]; v != "scope-a.ca.pem" {
		t.Fatalf("ca_file %v", v)
	}
}

func TestJoinWithoutBundleCA(t *testing.T) {
	h, root := setupHub(t)
	state, bundle, err := h.pairToBundle(root, "node-b")
	if err != nil {
		t.Fatal(err)
	}
	if _, err := h.complete(state, bundle); err != nil {
		t.Fatal(err)
	}
	if _, ok := readScope(t, state)["ca_file"]; ok {
		t.Fatal("ca_file set without a CA")
	}
	if _, err := os.Stat(state + "/scopes/scope-a.ca.pem"); err == nil {
		t.Fatal("CA file written without a CA")
	}
}

func TestApproveRefusesBadCAFile(t *testing.T) {
	h, root := setupHub(t)
	_, leaf, key := testCA(t, h.dir, "hub")
	junk := h.path("junk.pem")
	if err := os.WriteFile(junk, []byte("nope"), 0o600); err != nil {
		t.Fatal(err)
	}
	for i, f := range []string{leaf, key, junk, h.path("missing.pem")} {
		node := "node-" + string(rune('b'+i))
		if _, _, err := h.pairToBundle(root, node, "--ca", f); err == nil {
			t.Fatalf("--ca %s accepted", f)
		}
		if _, err := os.Stat(h.path("roster/node." + node)); err == nil {
			t.Fatal("refused --ca left a node record behind")
		}
		os.Remove(h.path("approver/pending/approve-scope-a.json")) // a refused --ca leaves the challenge pending
	}
}

// parseBundle splits a bundle text into its signed wrapper and inner bundle.
func parseBundle(t *testing.T, bundle string) (*thalmeshv1.SignedJoinBundle, *thalmeshv1.JoinBundle) {
	t.Helper()
	raw, _ := untext(bundle)
	var sb thalmeshv1.SignedJoinBundle
	var b thalmeshv1.JoinBundle
	if proto.Unmarshal(raw, &sb) != nil || proto.Unmarshal(sb.GetBundle(), &b) != nil {
		t.Fatal("bundle does not parse")
	}
	return &sb, &b
}

// remarshal rebuilds the bundle text with the admin's signature kept and
// mutate applied to the inner bundle (nil: unchanged).
func remarshal(t *testing.T, bundle string, mutate func(*thalmeshv1.JoinBundle)) string {
	t.Helper()
	sb, b := parseBundle(t, bundle)
	if mutate != nil {
		mutate(b)
	}
	sb.Bundle, _ = proto.MarshalOptions{Deterministic: true}.Marshal(b)
	out, _ := proto.Marshal(sb)
	return text(out)
}

// Changing the CA after the admin signed the bundle fails the signature; the
// same re-marshalling without the change completes.
func TestJoinRefusesTamperedCA(t *testing.T) {
	h, root := setupHub(t)
	ca, _, _ := testCA(t, h.dir, "hub")
	other, _, _ := testCA(t, h.dir, "evil")
	evil, _ := os.ReadFile(other)

	okState, okBundle, err := h.pairToBundle(root, "node-c", "--ca", ca)
	if err != nil {
		t.Fatal(err)
	}
	if _, err := h.complete(okState, remarshal(t, okBundle, nil)); err != nil {
		t.Fatalf("unchanged re-marshalled bundle refused: %v", err)
	}

	state, bundle, err := h.pairToBundle(root, "node-b", "--ca", ca)
	if err != nil {
		t.Fatal(err)
	}
	_, err = h.complete(state, remarshal(t, bundle, func(b *thalmeshv1.JoinBundle) { b.HubCaPem = evil }))
	if !errors.Is(err, pairing.ErrBundle) {
		t.Fatalf("tampered bundle: err %v, want pairing.ErrBundle", err)
	}
	if _, err := os.Stat(state + "/scopes/scope-a.ca.pem"); err == nil {
		t.Fatal("CA written for a refused bundle")
	}
}
