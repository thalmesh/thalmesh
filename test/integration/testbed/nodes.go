package testbed

import (
	"fmt"
	"path/filepath"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshlocalv1"
	"google.golang.org/protobuf/proto"
)

// HostDurable is the durable the host client reads the scope's LOCAL_IN through (host-in-<scope>).
const HostDurable = "host-in-" + ScopeName

// hostDurables are the LOCAL_IN durables the host client uses besides its own name. The agent grants a local client
// only the durables its config lists, so a missing one makes the client's subscribe fail.
var hostDurables = []string{HostDurable, "worker-in-" + ScopeName, "host-it"}

// Node is a node of the scope: its own nats-server, configured by its node agent (`thalmesh-agent`), and the agent.
type Node struct {
	ID            string
	Dir           string // the agent's state folder, where pairing wrote the node's keys
	Member        *Member
	Port, Monitor int
	Server, Agent *Proc
	hubHost       bool         // the node of a hub host: its local client is the hub service
	remote        bool         // NodeSpec.Remote
	extra         []ClientSpec // its local clients besides the host client
}

func newNode(spec NodeSpec, dir string, ports []int) *Node {
	n := &Node{ID: spec.ID, Dir: dir, Port: ports[0], Monitor: ports[1], extra: spec.Clients, remote: spec.Remote}
	n.Member = &Member{ID: spec.ID, Kind: kindNode, State: dir, Roles: spec.Roles}
	return n
}

// URL is the node server's client listener on loopback.
func (n *Node) URL() string { return fmt.Sprintf("nats://127.0.0.1:%d", n.Port) }

// HostSeed is the host client's LOCAL seed file, which the agent creates (contracts 2.1: <agent state>/local/host.nk).
func (n *Node) HostSeed() string { return filepath.Join(n.Dir, "local", "host.nk") }

// LocalSeed is the seed file the agent creates for a local client of that name.
func (n *Node) LocalSeed(client string) string { return filepath.Join(n.Dir, "local", client+".nk") }

func (n *Node) configPath() string { return filepath.Join(n.Dir, "agent.json") }

// writeNodeFiles writes the agent's config and lets the agent render its node server's config, which also creates the
// host client's seed. The scope is listed in the config, not read from the pairing's scope file: that file has no place for the
// CA the hubs' certificates chain to.
func (b *Bed) writeNodeFiles(n *Node) error {
	var urls []string
	for _, id := range b.Scope.Hubs {
		urls = append(urls, b.Hubs[id].LeafURL())
	}
	err := writeJSON(n.configPath(), map[string]any{
		"node":      n.ID,
		"state_dir": n.Dir,
		"listen":    fmt.Sprintf("127.0.0.1:%d", n.Port),
		"monitor":   fmt.Sprintf("127.0.0.1:%d", n.Monitor),
		"clients":   n.clients(),
		"scopes": []map[string]any{{
			"scope": b.Scope.Name, "mailbox": n.Member.Mailbox, "root_public_key": b.Scope.RootPublic,
			"hubs": b.Scope.Hubs, "hub_leaf_urls": urls, // ca_file comes from the scope file that pairing wrote
		}},
	})
	if err != nil {
		return err
	}
	return b.runDotnet(filepath.Join(n.Dir, "render.log"), b.Tools.Agent, "render-config", n.configPath())
}

// clients are the local clients of the node's agent: the host client and the spec's extra ones, or on a hub host only
// the hub service.
func (n *Node) clients() []map[string]any {
	if n.hubHost {
		return []map[string]any{{"name": "hub"}}
	}
	out := []map[string]any{{"name": "host", "durables": hostDurables}}
	for _, c := range n.extra {
		client := map[string]any{"name": c.Name}
		if len(c.Roles) > 0 {
			client["roles"] = map[string][]string{ScopeName: c.Roles}
		}
		out = append(out, client)
	}
	return out
}

// StartNodeServer starts (or restarts, keeping its store) the node's server and waits for its leaf.
func (b *Bed) StartNodeServer(n *Node) error {
	if err := b.StartNodeServerOnly(n); err != nil {
		return err
	}
	if !Eventually(15*time.Second, func() bool { return b.LeafHub(n) != "" }) {
		return fmt.Errorf("node %s: leaf to a hub did not come up\n%s", n.ID, n.Server.Tail(3000))
	}
	return nil
}

// StartNodeServerOnly starts (or restarts) the node's server without waiting for its leaf.
func (b *Bed) StartNodeServerOnly(n *Node) error {
	p, err := b.procs.start("server "+n.ID, filepath.Join(n.Dir, "server.log"), nil, b.Tools.NatsServer, "-c", filepath.Join(n.Dir, "server", "server.conf"))
	if err != nil {
		return err
	}
	n.Server = p
	if err := waitListening(n.Port, 10*time.Second); err != nil {
		return fmt.Errorf("node %s: %w\n%s", n.ID, err, p.Tail(2000))
	}
	return nil
}

// StartAgent starts the node's agent and waits until it answers local.v1.ctl.status.
func (b *Bed) StartAgent(n *Node) error {
	p, err := b.procs.start("agent "+n.ID, filepath.Join(n.Dir, "agent.log"), nil, b.Tools.Dotnet, b.Tools.Agent, "run", n.configPath())
	if err != nil {
		return err
	}
	n.Agent = p
	if !Eventually(30*time.Second, func() bool { return p.Running() && b.agentAnswers(n) }) {
		return fmt.Errorf("agent %s did not answer its status request\n%s", n.ID, p.Tail(4000))
	}
	return nil
}

// waitEpochKeys waits until each node's agent knows a current epoch key of every node and app, so mail to them can be
// sealed: the agents made and published theirs, and each got the others' from the hub.
func (b *Bed) waitEpochKeys() error {
	for _, n := range b.Nodes {
		if n.remote {
			continue
		}
		last := "no answer"
		ok := Eventually(45*time.Second, func() bool {
			view, err := b.LocalRoster(n)
			if err != nil {
				last = err.Error()
				return false
			}
			keyed := map[string]bool{}
			for _, r := range view.GetNodes() {
				keyed[r.GetNode()] = r.GetHasEpochKey()
			}
			last = fmt.Sprint(keyed)
			for id, other := range b.Nodes {
				if !keyed[id] && !other.remote {
					return false
				}
			}
			return keyed[AppOne]
		})
		if !ok {
			return fmt.Errorf("agent %s has no epoch key for every member: %s", n.ID, last)
		}
	}
	return nil
}

// LocalRoster asks a node's agent for its verified roster, as the host client does.
func (b *Bed) LocalRoster(n *Node) (*thalmeshlocalv1.RosterView, error) {
	nc, err := b.hostConn(n)
	if err != nil {
		return nil, err
	}
	defer nc.Close()
	data, err := proto.Marshal(&thalmeshlocalv1.RosterQuery{Scope: b.Scope.Name})
	if err != nil {
		return nil, err
	}
	reply, err := nc.Request("local.v1.ctl.roster.get", data, time.Second)
	if err != nil {
		return nil, err
	}
	var view thalmeshlocalv1.RosterView
	return &view, proto.Unmarshal(reply.Data, &view)
}
