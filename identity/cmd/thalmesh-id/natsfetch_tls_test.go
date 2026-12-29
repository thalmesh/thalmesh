package main

import (
	"crypto/tls"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/rosterdir"
)

// tlsListener accepts TLS connections with the certificate, reports each
// handshake's result and closes.
func tlsListener(t *testing.T, certFile, keyFile string) (addr string, handshakes <-chan error) {
	t.Helper()
	cert, err := tls.LoadX509KeyPair(certFile, keyFile)
	if err != nil {
		t.Fatal(err)
	}
	l, err := tls.Listen("tcp", "127.0.0.1:0", &tls.Config{Certificates: []tls.Certificate{cert}})
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { l.Close() })
	results := make(chan error, 16)
	go func() {
		for {
			c, err := l.Accept()
			if err != nil {
				return
			}
			_ = c.SetDeadline(time.Now().Add(5 * time.Second))
			results <- c.(*tls.Conn).Handshake()
			c.Close()
		}
	}()
	return l.Addr().String(), results
}

// Without any server: the fetcher completes TLS only with a hub whose
// certificate the pinned CA signed, and never dials without a CA or a URL
// that is not wss://.
func TestNATSFetcherTrustsOnlyThePinnedCA(t *testing.T) {
	dir := t.TempDir()
	caFile, certFile, keyFile := testCA(t, dir, "hub")
	otherCA, _, _ := testCA(t, dir, "other")
	kp, _ := userKey(t)
	seed, _ := kp.Seed()
	seedFile := filepath.Join(dir, "admin.nk")
	if err := os.WriteFile(seedFile, seed, 0o600); err != nil {
		t.Fatal(err)
	}
	addr, handshakes := tlsListener(t, certFile, keyFile)
	fetch := func(ca, url string) error {
		f := natsFetcher{seedFile: seedFile, caFile: ca, adminID: idkey.KeyID{1}, timeout: 5 * time.Second}
		return f.fetch("hub-a", []string{url}, "scope-a", storeNothing)
	}
	if err := fetch(caFile, "wss://"+addr); err == nil {
		t.Fatal("the test listener is not a NATS server")
	}
	if err := <-handshakes; err != nil {
		t.Fatalf("the pinned CA's hub was refused: %v", err)
	}
	if err := fetch(otherCA, "wss://"+addr); err == nil || !strings.Contains(err.Error(), "x509") {
		t.Errorf("a hub the pinned CA did not sign: %v", err)
	}
	if err := <-handshakes; err == nil {
		t.Error("the handshake with a hub the pinned CA did not sign completed")
	}
	for _, c := range []struct{ ca, url, want string }{
		{"", "wss://" + addr, "no pinned hub CA"},
		{caFile, "ws://" + addr, "not a wss:// URL"},
		{caFile, "nats://" + addr, "not a wss:// URL"},
	} {
		if err := fetch(c.ca, c.url); err == nil || !strings.Contains(err.Error(), c.want) {
			t.Errorf("fetch(%q, %q): %v, want %q", c.ca, c.url, err, c.want)
		}
	}
	select {
	case err := <-handshakes:
		t.Errorf("a refused fetch dialled the hub: %v", err)
	default:
	}
}

// The seed's NATS user picks the admin whose inbox the replies use; a user
// of no valid admin, and a file that is no seed, are refused.
func TestNATSFetcherForPicksTheSeedsAdmin(t *testing.T) {
	h, root := setup(t)
	rk, _ := rootKey("scope-a", root)
	seedFor := func(name string) (file, user string) {
		kp, user := userKey(t)
		seed, _ := kp.Seed()
		if err := os.WriteFile(h.path(name), seed, 0o600); err != nil {
			t.Fatal(err)
		}
		return h.path(name), user
	}
	seedB, userB := seedFor("b.nk")
	h.must("", "keygen", "--out", h.path("b.key"))
	h.must("", "roster", "add-admin", "--dir", h.path("roster"), "--scope", "scope-a", "--root-key", h.path("root.key"),
		"--admin-pub", adminPubOf(t, h, "b.key"), "--nats-user", userB)
	fetcher := func(seed string) (natsFetcher, error) {
		return natsFetcherFor(revokeFlags{natsSeed: seed, ca: "ca.pem"}, rk, rosterdir.Dir{Path: h.path("roster")}, h.now.UnixMilli())
	}
	b := idOf(t, h, "b.key")
	if f, err := fetcher(seedB); err != nil || f.adminID != b || f.seedFile != seedB || f.caFile != "ca.pem" {
		t.Fatalf("admin b's seed: %+v, %v", f, err)
	}
	stranger, _ := seedFor("stranger.nk")
	if _, err := fetcher(stranger); err == nil || !strings.Contains(err.Error(), "not the nats_user of exactly one valid admin") {
		t.Errorf("a stranger's seed: %v", err)
	}
	if _, err := fetcher(h.path("root.key")); err == nil {
		t.Error("a file that is no NATS seed was accepted")
	}
	putRevocation(t, h, "root.key", b, "")
	if _, err := fetcher(seedB); err == nil {
		t.Error("a revoked admin's seed was accepted")
	}
}
