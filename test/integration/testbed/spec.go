package testbed

import "fmt"

// NodeSpec describes one node of a bed (Options.Nodes).
type NodeSpec struct {
	ID string
	// Roles are the roles the node may hold, granted when it is enrolled.
	Roles []string
	// Clients are its local clients besides the host client.
	Clients []ClientSpec
	// Scheduler is the role whose holder the node takes task orders from, written as a SchedulerClaim; "" for no claim.
	Scheduler string
	// Remote says that the node runs on another machine: it is enrolled, but the bed starts nothing for it. Whoever
	// runs it takes its state folder (Node.Dir) there.
	Remote bool
}

// ClientSpec describes a local client that a scenario drives itself (Bed.LocalClient).
type ClientSpec struct {
	// Name is the client's name in the agent's config, and of its durable of LOCAL_IN.
	Name string
	// Roles are the roles the client may take for its node.
	Roles []string
}

func (o Options) address() string {
	if o.Address != "" {
		return o.Address
	}
	return "127.0.0.1"
}

func (o Options) hubs() []string {
	if len(o.Hubs) > 0 {
		return o.Hubs
	}
	return []string{HubOne, HubTwo}
}

func (o Options) nodes() []NodeSpec {
	if len(o.Nodes) > 0 {
		return o.Nodes
	}
	return []NodeSpec{{ID: NodeA}, {ID: NodeB}}
}

// claimSchedulers writes the claims the node specs ask for, once the hubs hold every member's record.
func (b *Bed) claimSchedulers() error {
	for _, spec := range b.specs {
		if spec.Scheduler == "" {
			continue
		}
		if err := b.Claim(spec.ID, spec.Scheduler); err != nil {
			return fmt.Errorf("claim %s for %s: %w", spec.ID, spec.Scheduler, err)
		}
	}
	return nil
}

// Claim makes a host follow the holder of a scheduler role, as the admin, and puts the claim on every hub.
func (b *Bed) Claim(host, role string) error {
	rec, err := b.Scope.Claim(host, role)
	if err != nil {
		return err
	}
	return b.PutOnAllHubs(rec)
}
