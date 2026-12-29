package main

import (
	"bytes"
	"fmt"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// harness runs commands in-process with a fixed clock.
type harness struct {
	t       *testing.T
	dir     string
	now     time.Time
	devices int
	hubs    fakeHubs
	// approved is what the approver's last step printed in pair.
	approved string
}

func (h *harness) run(stdin string, args ...string) (string, error) {
	var out bytes.Buffer
	err := run(env{stdin: strings.NewReader(stdin), stdout: &out, now: func() time.Time { return h.now }, fetch: h.hubs}, args)
	return out.String(), err
}

func (h *harness) must(stdin string, args ...string) string {
	h.t.Helper()
	out, err := h.run(stdin, args...)
	if err != nil {
		h.t.Fatalf("%v: %v\n%s", args, err, out)
	}
	return out
}

// field returns the value after "name " in out.
func field(t *testing.T, out, name string) string {
	t.Helper()
	for _, line := range strings.Split(out, "\n") {
		if v, ok := strings.CutPrefix(line, name+" "); ok {
			return v
		}
	}
	t.Fatalf("no %q in %q", name, out)
	return ""
}

func (h *harness) path(p string) string { return filepath.Join(h.dir, p) }

// setup makes a scope with root, one admin and hub-a listed as hub.
func setup(t *testing.T) (*harness, string) {
	h := &harness{t: t, dir: t.TempDir(), now: time.UnixMilli(1_800_000_000_000)}
	root := field(t, h.must("", "keygen", "--out", h.path("root.key")), "public_key")
	admin := field(t, h.must("", "keygen", "--out", h.path("admin.key")), "public_key")
	h.must("", "roster", "init", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", admin, "--nats-user", natsUserFor("admin.key"), "--hub", "hub-a")
	return h, root
}

// pair runs a full pairing of node into the scope and returns the
// device's last output.
func (h *harness) pair(root, node, answer string, extra ...string) (string, error) {
	h.devices++
	state := h.path(fmt.Sprintf("dev-%d-%s", h.devices, node))
	c := field(h.t, h.must("", "pair", "join", "--state", state, "--scope", "scope-a", "--node", node), "commitment")
	approver := []string{"--state", h.path("approver"), "--scope", "scope-a", "--root-pub", root, "--admin-key", h.path("admin.key")}
	ch := field(h.t, h.must("", append([]string{"pair", "approve", "begin", "--commitment", c}, approver...)...), "challenge")
	rev := h.must("", "pair", "join", "--state", state, "--scope", "scope-a", "--challenge", ch)
	args := append([]string{"pair", "approve", "finish", "--dir", h.path("roster"), "--request", field(h.t, rev, "request")}, approver...)
	if slices.Contains(extra, "hub") {
		extra = append(extra, "--app-ws-url", "wss://"+node+".invalid:443")
	}
	out, err := h.run(answer+"\n", append(args, extra...)...)
	h.approved = out
	if err != nil {
		return out, err
	}
	if !strings.Contains(out, field(h.t, rev, "code")) {
		h.t.Fatalf("approver did not show the device's code %s: %s", field(h.t, rev, "code"), out)
	}
	return h.run("", "pair", "join", "--state", state, "--scope", "scope-a", "--complete", field(h.t, out, "bundle"))
}

func TestPairRotateShow(t *testing.T) {
	h, root := setup(t)
	if out, err := h.pair(root, "hub-a", "y", "--role", "hub", "--hub-leaf-url", "tls://hub-a.invalid:7422"); err != nil {
		t.Fatalf("hub: %v %s", err, out)
	}
	if out, err := h.pair(root, "node-b", "y"); err != nil || !strings.Contains(out, "joined scope scope-a as node-b with 1 hubs") {
		t.Fatalf("node-b: %v %s", err, out)
	}
	h.must("", "epoch", "rotate", "--state", h.path("dev-2-node-b"), "--scope", "scope-a", "--dir", h.path("roster"))
	show := h.must("", "roster", "show", "--dir", h.path("roster"), "--scope", "scope-a", "--root-pub", root)
	if !strings.Contains(show, "hub hub-a tls://hub-a.invalid:7422") || !strings.Contains(field(t, show, "node node-b"), "epoch key ") ||
		strings.Contains(show, "rejected") {
		t.Fatalf("show:\n%s", show)
	}
}

func TestRefusals(t *testing.T) {
	h, root := setup(t)
	if _, err := h.pair(root, "hub-a", "y", "--role", "hub"); err != nil {
		t.Fatal(err)
	}
	// A "no" at the code prompt signs nothing.
	if _, err := h.pair(root, "node-c", "n"); err == nil || !strings.Contains(err.Error(), "nothing signed") {
		t.Fatalf("no answer: %v", err)
	}
	// An enrolled node id is refused unless re-enrolment is asked for.
	if _, err := h.pair(root, "hub-a", "y"); err == nil || !strings.Contains(err.Error(), "already enrolled") {
		t.Fatalf("existing node id: %v", err)
	}
	// The device answers one challenge only, also from another approver.
	state := h.path("dev-node-d")
	c := field(t, h.must("", "pair", "join", "--state", state, "--scope", "scope-a", "--node", "node-d"), "commitment")
	first := []string{"--scope", "scope-a", "--root-pub", root, "--admin-key", h.path("admin.key"), "--commitment", c}
	ch1 := field(t, h.must("", append([]string{"pair", "approve", "begin", "--state", h.path("ap1")}, first...)...), "challenge")
	ch2 := field(t, h.must("", append([]string{"pair", "approve", "begin", "--state", h.path("ap2")}, first...)...), "challenge")
	if _, err := h.run("", append([]string{"pair", "approve", "begin", "--state", h.path("ap1")}, first...)...); err == nil {
		t.Fatal("second begin for the same commitment accepted")
	}
	h.must("", "pair", "join", "--state", state, "--scope", "scope-a", "--challenge", ch1)
	if _, err := h.run("", "pair", "join", "--state", state, "--scope", "scope-a", "--challenge", ch2); err == nil {
		t.Fatal("second challenge accepted")
	}
	// Pending state expires after 15 minutes.
	h.now = h.now.Add(16 * time.Minute)
	if _, err := h.run("", "pair", "join", "--state", state, "--scope", "scope-a", "--challenge", ch1); err == nil ||
		!strings.Contains(err.Error(), "expired") {
		t.Fatalf("expired pending: %v", err)
	}
}

// keyIDOf returns the key id of a key file.
func keyIDOf(t *testing.T, h *harness, file string) string {
	k, err := idkey.LoadIdentityKey(h.path(file))
	if err != nil {
		t.Fatal(err)
	}
	return k.PublicKey().KeyID().String()
}
