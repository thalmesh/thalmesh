package testbed

import (
	"cmp"
	"encoding/base64"
	"encoding/hex"
	"fmt"
	"net"
	"path/filepath"
	"strconv"
	"time"
)

// Hub is one hub host of the scope: its nats-server and the hub service (`thalmesh-hub run`), which stores the
// roster, renders and reloads the server's config, and keeps MAIL and the mailbox consumers. Its first config comes
// from `thalmesh-hub config render`, because the service needs a running server.
type Hub struct {
	ID                        string
	Dir                       string
	Listen, Monitor, Leaf, WS int
	Member                    *Member
	Server, Service           *Proc
	Host                      *Node // the hub host's node server and agent; only with Options.HubAgents
	service, state, system    NKey
	certs                     Certs
	address                   string // where leaves and WebSockets are served
	advertise                 string // Options.Advertise
}

func newHub(id, dir, address string, certs Certs, ports []int) (*Hub, error) {
	var err error
	h := &Hub{ID: id, Dir: dir, address: address, Listen: ports[0], Monitor: ports[1], Leaf: ports[2], WS: ports[3], certs: certs}
	h.Member = &Member{ID: id, Kind: kindNode, State: filepath.Join(dir, "state"), Roles: []string{"hub"},
		LeafURLs: []string{h.LeafURL()}, AppURLs: []string{h.WSURL()}}
	for _, k := range []*NKey{&h.service, &h.state, &h.system, &h.Member.Peer} {
		if *k, err = NewNKey(); err != nil {
			return nil, err
		}
	}
	return h, nil
}

// LeafURL is what nodes dial; WSURL is what apps and the other hubs dial. Both speak TLS under the scope's CA.
func (h *Hub) LeafURL() string { return "tls://" + h.served(h.Leaf) }

// WSURL is the hub's WebSocket listener.
func (h *Hub) WSURL() string { return "wss://" + h.served(h.WS) }

func (h *Hub) served(port int) string { return net.JoinHostPort(h.address, strconv.Itoa(port)) }

// URL is the hub's client listener, for the hub service and an admin on the hub host.
func (h *Hub) URL() string { return fmt.Sprintf("nats://127.0.0.1:%d", h.Listen) }

func (h *Hub) path(name string) string { return filepath.Join(h.Dir, name) }

// BootstrapPath is the file of records the hub service stored at its first start.
func (h *Hub) BootstrapPath() string { return h.path("bootstrap.pb") }

// writeHubFiles writes the hub's settings, seeds, service options, bootstrap records and first server config.
func (b *Bed) writeHubFiles(h *Hub) error {
	seeds := map[string]string{"service.nk": h.service.Seed, "state.nk": h.state.Seed, "system.nk": h.system.Seed, "peer.nk": h.Member.Peer.Seed}
	for name, seed := range seeds {
		if err := writeAtomic(h.path(name), []byte(seed)); err != nil {
			return err
		}
	}
	if err := writeJSON(h.path("settings.json"), h.settings(b.Scope.Name)); err != nil {
		return err
	}
	opts, err := b.serviceOptions(h)
	if err != nil {
		return err
	}
	if err := writeJSON(h.path("service.json"), opts); err != nil {
		return err
	}
	if err := b.Scope.WriteBootstrap(h.path("bootstrap.pb")); err != nil {
		return err
	}
	if err := b.Scope.WriteSnapshot(h.path("roster.json")); err != nil {
		return err
	}
	return b.runDotnet(h.path("render.log"), b.Tools.HubCLI, "config", "render",
		"--settings", h.path("settings.json"), "--roster", b.Scope.Name+"="+h.path("roster.json"), "--out", h.path("hub.conf"))
}

func (h *Hub) settings(scope string) map[string]any {
	addr := func(port int) string { return fmt.Sprintf("127.0.0.1:%d", port) }
	return map[string]any{
		"server_name":    h.ID,
		"listen":         addr(h.Listen),
		"monitor":        addr(h.Monitor),
		"leaf_listen":    h.served(h.Leaf),
		"leaf_advertise": cmp.Or(h.advertise, h.served(h.Leaf)),
		"websocket":      map[string]any{"listen": h.served(h.WS)},
		"tls":            map[string]any{"cert": h.certs.Cert, "key": h.certs.Key},
		"store_dir":      h.path("js"),
		"system_user":    h.system.Public,
		"scopes": []map[string]any{{
			"scope": scope, "node": h.ID, "service_user": h.service.Public, "state_user": h.state.Public,
		}},
	}
}

// serviceOptions name the host's node server and the hub client's seed only when the hub host has a node agent
// (Options.HubAgents): the hub-role lease loop needs the agent to sign leases.
func (b *Bed) serviceOptions(h *Hub) (map[string]any, error) {
	root, err := hex.DecodeString(b.Scope.RootPublic)
	if err != nil {
		return nil, err
	}
	opts := map[string]any{
		"settings": h.path("settings.json"), "hub_conf": h.path("hub.conf"), "nats_server": b.Tools.NatsServer,
		"pid_file": h.path("server.pid"), "system_seed_file": h.path("system.nk"),
		"scopes": []map[string]any{{
			"scope": b.Scope.Name, "seed_file": h.path("service.nk"), "state_seed_file": h.path("state.nk"),
			"root_public_key": base64.StdEncoding.EncodeToString(root), "bootstrap_records": h.path("bootstrap.pb"),
			"peer_seed_file": h.path("peer.nk"), "peer_ca_file": h.certs.CA,
		}},
	}
	if h.Host != nil {
		opts["local_agent"] = map[string]any{"url": h.Host.URL(), "seed_file": h.Host.LocalSeed("hub")}
	}
	return opts, nil
}

// StartHub starts (or restarts, keeping its store) a hub's server and hub service, and waits until the service has
// made every enrolled member's mailbox consumer.
func (b *Bed) StartHub(h *Hub) error {
	p, err := b.procs.start("hub "+h.ID, h.path("server.log"), nil, b.Tools.NatsServer, "-c", h.path("hub.conf"), "-P", h.path("server.pid"))
	if err != nil {
		return err
	}
	h.Server = p
	if err := waitListening(h.Listen, 10*time.Second); err != nil {
		return fmt.Errorf("hub %s: %w\n%s", h.ID, err, p.Tail(2000))
	}
	h.Service, err = b.procs.start("hub service "+h.ID, h.path("service.log"), nil, b.Tools.Dotnet, b.Tools.HubCLI, "run", "--service", h.path("service.json"))
	if err != nil {
		return err
	}
	return b.WaitConsumers(h, 30*time.Second)
}

// CrashHub kills a hub's server and service at once, like a host that lost power.
func (b *Bed) CrashHub(h *Hub) {
	h.Service.Kill()
	h.Server.Kill()
}

// WaitConsumers waits until a hub has the mailbox consumer of every member enrolled so far.
func (b *Bed) WaitConsumers(h *Hub, within time.Duration) error {
	missing := ""
	ok := Eventually(within, func() bool {
		for _, m := range b.Scope.Members {
			if has, err := b.HasConsumer(h, m.Mailbox); err != nil || !has {
				missing = fmt.Sprintf("%s (%v)", m.ID, err)
				return false
			}
		}
		return true
	})
	if !ok {
		return fmt.Errorf("hub %s: no mailbox consumer for %s within %s\n%s", h.ID, missing, within, h.Service.Tail(3000))
	}
	return nil
}

// runDotnet runs a .NET tool to completion; a non-zero exit is an error with the log's tail.
func (b *Bed) runDotnet(logPath, dll string, args ...string) error {
	p, err := b.procs.start(filepath.Base(dll), logPath, nil, b.Tools.Dotnet, append([]string{dll}, args...)...)
	if err != nil {
		return err
	}
	select {
	case <-p.done:
	case <-time.After(60 * time.Second):
		p.Kill()
		return fmt.Errorf("%s %v: timed out\n%s", filepath.Base(dll), args[0], p.Tail(2000))
	}
	if p.err != nil {
		return fmt.Errorf("%s %v: %w\n%s", filepath.Base(dll), args[0], p.err, p.Tail(2000))
	}
	return nil
}
