package testbed

import (
	"os"
	"path/filepath"
	"testing"
	"time"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
)

// The testbed's names: generic and made up (no host names, no people).
const (
	ScopeName = "scope-it"
	HubOne    = "h1"
	HubTwo    = "h2"
	NodeA     = "node-a"
	NodeB     = "node-b"
	AppOne    = "app-1"

	kindNode = thalmeshv1.DeviceKind_DEVICE_KIND_NODE
	kindApp  = thalmeshv1.DeviceKind_DEVICE_KIND_APP
)

// Bed is one running testbed: two independent hubs, the nodes with their agents, and an enrolled app.
type Bed struct {
	T     testing.TB
	Tools Tools
	Dir   string
	Scope *Scope
	Hubs  map[string]*Hub
	Nodes map[string]*Node
	App   *Member
	specs []NodeSpec
	opts  Options
	certs Certs
	procs procs
	ports ports
}

// Options choose parts of the testbed that most scenarios do not need.
type Options struct {
	// HubAgents gives each hub host a node server and a node agent, and the hub service its local_agent, so that the
	// hub-role lease loop runs: the agent signs the hub's leases.
	HubAgents bool
	// Nodes are the scope's nodes besides the hubs. Without it: NodeA and NodeB, with the host client only.
	Nodes []NodeSpec
	// Hubs are the ids of the hubs. Without it: HubOne and HubTwo.
	Hubs []string
	// Address is the IP address of this machine on which the hubs listen for leaves and WebSockets, so that another
	// machine can reach them. Without it: 127.0.0.1.
	Address string
	// Advertise is the address that the hubs tell nodes to dial, for a node that reaches them through a relay on its
	// own loopback. Without it: the address the hubs listen on.
	Advertise string
}

// Start sets a scope up in the order an operator does: enrol the hubs and start them, enrol the nodes and the app and
// put their records on the hubs, start each node's server and agent. Everything is stopped when the test ends.
func Start(t testing.TB) *Bed { return StartWith(t, Options{}) }

// StartWith is Start with options.
func StartWith(t testing.TB, opts Options) *Bed {
	t.Helper()
	tools, err := ToolsFromEnv()
	if err != nil {
		t.Fatal(err)
	}
	b := &Bed{T: t, Tools: tools, Dir: t.TempDir(), Hubs: map[string]*Hub{}, Nodes: map[string]*Node{}, specs: opts.nodes(), opts: opts}
	b.procs.pidFile = tools.PidFile
	b.procs.home = filepath.Join(b.Dir, "home")
	if err := os.MkdirAll(b.procs.home, 0o700); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(b.Close)
	for _, step := range []func() error{b.startHubs, b.enrolMembers, b.claimSchedulers, b.startNodes, b.waitEpochKeys} {
		if err := step(); err != nil {
			t.Fatal(err)
		}
	}
	return b
}

func (b *Bed) startHubs() error {
	var err error
	if b.certs, err = newCerts(filepath.Join(b.Dir, "tls"), b.opts.address()); err != nil {
		return err
	}
	ids := b.opts.hubs()
	if b.Scope, err = NewScope(b.Tools.IDCLI, filepath.Join(b.Dir, "scope"), ScopeName, ids); err != nil {
		return err
	}
	b.Scope.CAFile = b.certs.CA
	var members []*Member
	for _, id := range ids {
		hubPorts, err := b.ports.pick(4)
		if err != nil {
			return portsError("hub "+id, err)
		}
		if b.Hubs[id], err = newHub(id, filepath.Join(b.Dir, id), b.opts.address(), b.certs, hubPorts); err != nil {
			return err
		}
		b.Hubs[id].advertise = b.opts.Advertise
		members = append(members, b.Hubs[id].Member)
	}
	if err := b.Scope.EnrolHubs(members); err != nil {
		return err
	}
	for _, id := range ids {
		if err := b.prepareHubHost(b.Hubs[id]); err != nil {
			return err
		}
		if err := b.writeHubFiles(b.Hubs[id]); err != nil {
			return err
		}
	}
	for _, id := range ids {
		b.ports.release(b.Hubs[id].ports()...)
		if err := b.StartHub(b.Hubs[id]); err != nil {
			return err
		}
	}
	return nil
}

// enrolMembers pairs the nodes and the app and puts every record of the roster folder on every hub, as the admin, so a
// bed start does not wait for the hub-to-hub roster copy (it runs once a minute). The roster scenario shows the copy.
func (b *Bed) enrolMembers() error {
	for _, spec := range b.specs {
		nodePorts, err := b.ports.pick(2)
		if err != nil {
			return portsError("node "+spec.ID, err)
		}
		n := newNode(spec, filepath.Join(b.Dir, spec.ID), nodePorts)
		b.Nodes[spec.ID] = n
		if err := b.Scope.Enrol(n.Member); err != nil {
			return err
		}
	}
	b.App = &Member{ID: AppOne, Kind: kindApp, State: filepath.Join(b.Dir, AppOne)}
	if err := b.Scope.Enrol(b.App); err != nil {
		return err
	}
	recs, err := b.Scope.Records()
	if err != nil {
		return err
	}
	if err := b.PutOnAllHubs(recs...); err != nil {
		return err
	}
	for _, id := range b.Scope.Hubs {
		if err := b.WaitConsumers(b.Hubs[id], 30*time.Second); err != nil {
			return err
		}
	}
	return nil
}

func (b *Bed) startNodes() error {
	for _, spec := range b.specs {
		if spec.Remote {
			continue
		}
		if err := b.writeNodeFiles(b.Nodes[spec.ID]); err != nil {
			return err
		}
	}
	for _, spec := range b.specs {
		if spec.Remote {
			continue
		}
		n := b.Nodes[spec.ID]
		b.ports.release(n.ports()...)
		if err := b.StartNodeServer(n); err != nil {
			return err
		}
		if err := b.StartAgent(n); err != nil {
			return err
		}
	}
	return b.startHubHosts()
}

// Revoke puts a member's revocation on one hub, as the admin. That hub cuts the member off; the other hub gets the
// record through the hub-to-hub roster copy.
func (b *Bed) Revoke(h *Hub, id string) error {
	rec, err := b.Scope.Revocation(id)
	if err != nil {
		return err
	}
	return b.PutRecords(h, rec)
}

// Close stops every process the testbed started. On failure it prints the tails of their logs.
func (b *Bed) Close() {
	if b.T.Failed() {
		b.procs.mu.Lock()
		for _, p := range b.procs.list {
			b.T.Logf("---- %s (%s)\n%s", p.Name, p.Log, p.Tail(3000))
		}
		b.procs.mu.Unlock()
	}
	b.procs.stopAll()
	b.ports.releaseAll()
	if b.T.Failed() && os.Getenv("IT_KEEP") == "1" {
		b.keepRun()
	}
}
