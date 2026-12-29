package testbed

import (
	"fmt"
	"net"
)

// ports hands out loopback ports and keeps every one of them open until release, so that no later pick (and no other
// process that asks the system for a free port) can get it before its owner has started and bound it. A held
// listener's port cannot be handed out again. The URLs go into signed records before
// anything starts, so a port has to be known long before its process binds it.
type ports struct {
	held map[int]net.Listener
}

// pick returns n distinct free ports on 127.0.0.1 and holds them.
func (p *ports) pick(n int) ([]int, error) {
	if p.held == nil {
		p.held = map[int]net.Listener{}
	}
	out := make([]int, 0, n)
	for len(out) < n {
		l, err := net.Listen("tcp", "127.0.0.1:0")
		if err != nil {
			return nil, err
		}
		port := l.Addr().(*net.TCPAddr).Port
		p.held[port] = l
		out = append(out, port)
	}
	return out, nil
}

// release closes the listeners of these ports, just before their processes start.
func (p *ports) release(ports ...int) {
	for _, port := range ports {
		if l, ok := p.held[port]; ok {
			l.Close()
			delete(p.held, port)
		}
	}
}

// releaseAll closes whatever is still held.
func (p *ports) releaseAll() {
	for port := range p.held {
		p.release(port)
	}
}

func (h *Hub) ports() []int { return []int{h.Listen, h.Monitor, h.Leaf, h.WS} }

func (n *Node) ports() []int { return []int{n.Port, n.Monitor} }

func portsError(what string, err error) error { return fmt.Errorf("pick ports for %s: %w", what, err) }
