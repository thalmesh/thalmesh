package testbed

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"time"
)

// SendOut is the bus driver's answer to a send through the host client's Bus.
type SendOut struct {
	EnvelopeID string `json:"envelope_id"`
	Seq        uint64 `json:"seq"`
	State      string `json:"state"`
	Reason     string `json:"reason"`
	Error      string `json:"error"`
}

// StateOut is the bus driver's answer to Bus.State.
type StateOut struct {
	Phase    string `json:"phase"`
	Attempts uint32 `json:"attempts"`
	Reason   string `json:"reason"`
	Error    string `json:"error"`
}

// Delivery is one Body a driver received, as a JSON line.
type Delivery struct {
	Node       string `json:"node"`
	EnvelopeID string `json:"envelope_id"`
	Kind       string `json:"kind"`
	Text       string `json:"text"`
}

// Send sends an assistant note from node's host client to a mailbox, with an idempotency key.
func (b *Bed) Send(n *Node, mailbox, text, idem string) (SendOut, error) {
	var out SendOut
	err := b.ctOnce(n, &out, "send", "--to", mailbox, "--text", text, "--idem", idem)
	return out, err
}

// State asks node's agent, through the host client's Bus, where an envelope is.
func (b *Bed) State(n *Node, envelopeID string) (StateOut, error) {
	var out StateOut
	err := b.ctOnce(n, &out, "state", "--id", envelopeID)
	return out, err
}

// AgentView is what node's agent tells the host client's Bus: its status, and the members of the scope.
type AgentView struct {
	Scopes []struct {
		Scope  string `json:"scope"`
		Hub    string `json:"hub"`
		LeafUp bool   `json:"leaf_up"`
	} `json:"scopes"`
	Nodes []struct {
		Node    string `json:"node"`
		Mailbox string `json:"mailbox"`
	} `json:"nodes"`
}

// AgentView asks node's agent through the host client's Bus.
func (b *Bed) AgentView(n *Node) (AgentView, error) {
	var out AgentView
	if err := b.ctOnce(n, &out, "status"); err != nil {
		return out, err
	}
	err := b.ctOnce(n, &out, "roster")
	return out, err
}

// errNoBusDriver fails a scenario that needs the host client's bus when its driver was not built (IT_SKIP_BUS=1).
var errNoBusDriver = errors.New("IT_BUS_DRIVER is not set: this scenario needs the host client's bus driver")

func (b *Bed) busArgs(n *Node, cmd string) []string {
	return []string{cmd, "--url", n.URL(), "--seed", n.HostSeed(), "--scope", b.Scope.Name}
}

func (b *Bed) ctOnce(n *Node, out any, cmd string, args ...string) error {
	if b.Tools.BusDriver == "" {
		return errNoBusDriver
	}
	ctx, cancel := context.WithTimeout(context.Background(), childTimeout)
	defer cancel()
	c := exec.CommandContext(ctx, b.Tools.BusDriver, append(b.busArgs(n, cmd), args...)...)
	c.WaitDelay = 5 * time.Second // a grandchild that holds the pipe cannot keep Wait blocked
	var stderr bytes.Buffer
	c.Stderr = &stderr
	data, err := c.Output()
	if ctx.Err() != nil {
		return fmt.Errorf("bus driver %s hung: killed after %s: %s", cmd, childTimeout, stderr.String())
	}
	if err != nil {
		return fmt.Errorf("bus driver %s: %w: %s", cmd, err, stderr.String())
	}
	if err := json.Unmarshal(bytes.TrimSpace(data), out); err != nil {
		return fmt.Errorf("bus driver %s: %w: %q", cmd, err, data)
	}
	return nil
}

// Recv is a running receiving driver.
type Recv struct {
	proc *Proc
	out  string
}

// StartRecv starts node's host client subscribing to assistant notes on LOCAL_IN through durable. It ends after
// count Bodies plus a quiet period in which no further Body may arrive, or after within.
func (b *Bed) StartRecv(n *Node, durable string, count int, within time.Duration) (*Recv, error) {
	if b.Tools.BusDriver == "" {
		return nil, errNoBusDriver
	}
	args := append(b.busArgs(n, "recv"), "--durable", durable, "--count", strconv.Itoa(count), "--timeout", within.String())
	return b.startDriver("recv "+n.ID, filepath.Join(n.Dir, "recv-"+durable), b.Tools.BusDriver, args...)
}

func (b *Bed) startDriver(name, base, bin string, args ...string) (*Recv, error) {
	out := base + ".out"
	if err := os.WriteFile(out, nil, 0o600); err != nil {
		return nil, err
	}
	p, err := b.procs.start(name, base+".log", []string{"IT_OUT=" + out}, bin, args...)
	if err != nil {
		return nil, err
	}
	return &Recv{proc: p, out: out}, nil
}

// Wait waits for the driver to end and returns what it received. A non-zero exit is an error.
func (r *Recv) Wait(within time.Duration) ([]Delivery, error) {
	select {
	case <-r.proc.done:
	case <-time.After(within):
		r.proc.Kill()
		return nil, fmt.Errorf("%s did not end within %s\n%s", r.proc.Name, within, r.proc.Tail(2000))
	}
	got, perr := readDeliveries(r.out)
	if r.proc.err != nil {
		return got, fmt.Errorf("%s: %w\n%s", r.proc.Name, r.proc.err, r.proc.Tail(2000))
	}
	return got, perr
}

func readDeliveries(path string) ([]Delivery, error) {
	f, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	var got []Delivery
	sc := bufio.NewScanner(f)
	for sc.Scan() {
		var d Delivery
		if err := json.Unmarshal(sc.Bytes(), &d); err != nil {
			return got, fmt.Errorf("driver output %q: %w", sc.Text(), err)
		}
		got = append(got, d)
	}
	return got, sc.Err()
}
