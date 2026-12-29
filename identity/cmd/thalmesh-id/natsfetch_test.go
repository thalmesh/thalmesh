package main

import (
	"fmt"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"testing"
	"time"

	"github.com/nats-io/nats.go"
	"github.com/nats-io/nkeys"
	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// natsServer is the repo's pinned nats-server (.tools/bin), if present.
const natsServer = "../../../.tools/bin/nats-server"

func freePort(t *testing.T) int {
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	defer l.Close()
	return l.Addr().(*net.TCPAddr).Port
}

func userKey(t *testing.T) (nkeys.KeyPair, string) {
	kp, err := nkeys.CreateUser()
	if err != nil {
		t.Fatal(err)
	}
	pub, _ := kp.PublicKey()
	return kp, pub
}

// The fetcher reads every page as an admin user over a loopback wss://
// WebSocket verified against the pinned test CA, with replies under
// _INBOX_<admin key id> only. ws://, no CA and another CA are refused.
func TestNATSFetcherReadsEveryPage(t *testing.T) {
	if _, err := os.Stat(natsServer); err != nil {
		t.Skip("no nats-server in .tools/bin")
	}
	dir := t.TempDir()
	admin, _ := idkey.GenerateKey()
	adminID := admin.PublicKey().KeyID()
	adminKP, adminUser := userKey(t)
	seed, _ := adminKP.Seed()
	seedFile := filepath.Join(dir, "admin.nk")
	if err := os.WriteFile(seedFile, seed, 0o600); err != nil {
		t.Fatal(err)
	}
	caFile, certFile, keyFile := testCA(t, dir, "hub")
	otherCA, _, _ := testCA(t, dir, "other")
	svcKP, svcUser := userKey(t)
	port, wsPort := freePort(t), freePort(t)
	conf := fmt.Sprintf(`listen: "127.0.0.1:%d"
websocket { listen: "127.0.0.1:%d", tls { cert_file: %q, key_file: %q } }
authorization { users: [
  { nkey: %s, permissions: { publish: ["scope-a.hub.roster.get"], subscribe: ["_INBOX_%s.>"] } },
  { nkey: %s }
] }
`, port, wsPort, certFile, keyFile, adminUser, adminID, svcUser)
	confFile := filepath.Join(dir, "server.conf")
	if err := os.WriteFile(confFile, []byte(conf), 0o600); err != nil {
		t.Fatal(err)
	}
	srv := exec.Command(natsServer, "-c", confFile)
	if err := srv.Start(); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = srv.Process.Kill(); _ = srv.Wait() })
	serveRoster(t, port, svcKP)
	wss := []string{fmt.Sprintf("wss://127.0.0.1:%d", wsPort)}
	pull := func(ca string, urls []string) (int, error) {
		f := natsFetcher{seedFile: seedFile, caFile: ca, adminID: adminID, timeout: 5 * time.Second}
		got := 0
		err := f.fetch("hub-a", urls, "scope-a", func(recs []*thalmeshv1.SignedRecord) error {
			got += len(recs)
			return nil
		})
		return got, err
	}
	if got, err := pull(caFile, wss); err != nil || got != 5 {
		t.Fatalf("fetched %d records, err %v; want 5 over three pages", got, err)
	}
	if _, err := pull("", wss); err == nil {
		t.Error("fetched without a pinned CA")
	}
	if _, err := pull(otherCA, wss); err == nil {
		t.Error("fetched from a hub whose certificate the pinned CA did not sign")
	}
	if _, err := pull(caFile, []string{fmt.Sprintf("ws://127.0.0.1:%d", wsPort)}); err == nil {
		t.Error("fetched over ws://")
	}
}

// serveRoster answers roster.get as the hub service would: five records in
// pages of two.
func serveRoster(t *testing.T, port int, kp nkeys.KeyPair) {
	pub, _ := kp.PublicKey()
	var nc *nats.Conn
	var err error
	for range 50 { // the server is starting
		nc, err = nats.Connect(fmt.Sprintf("nats://127.0.0.1:%d", port), nats.Nkey(pub, kp.Sign))
		if err == nil {
			break
		}
		time.Sleep(100 * time.Millisecond)
	}
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(nc.Close)
	_, err = nc.Subscribe("scope-a.hub.roster.get", func(m *nats.Msg) {
		var q thalmeshv1.RosterGet
		_ = proto.Unmarshal(m.Data, &q)
		first := int(q.GetAfterRevision())
		chunk := &thalmeshv1.RosterChunk{Revision: uint64(min(first+2, 5)), More: first+2 < 5}
		for i := first; i < min(first+2, 5); i++ {
			chunk.Records = append(chunk.Records, &thalmeshv1.SignedRecord{Record: []byte{byte(i)}})
		}
		b, _ := proto.Marshal(chunk)
		_ = m.Respond(b)
	})
	if err != nil {
		t.Fatal(err)
	}
	if err := nc.Flush(); err != nil {
		t.Fatal(err)
	}
}
