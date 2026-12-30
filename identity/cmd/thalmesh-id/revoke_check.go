package main

import (
	"errors"
	"fmt"
	"slices"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// check evaluates the roster with every planned write applied and compares
// it with the roster before: the target must be out, a re-signing admin
// must be valid, every kept node must be valid (on the key it had, if it was
// valid), nothing may become valid that --allow-revive does not name, and
// nothing may drop out but the target and the nodes the operator dropped. A
// kept node that was valid on the same key is not revived; any other one
// must be named with --allow-revive too: keeping a record does not say that
// its node may come back. Every kept revocation must count by itself, and
// every kept claim as before. An
// --allow-revive id that the plan does not revive is refused.
func (p *planner) check(plan []write) error {
	after := evaluate(p.root, p.snap, plan, p.now)
	if after.IsAdmin(p.id) {
		return errors.New("the admin would still be valid after its revocation")
	}
	if p.resigner != nil && !after.IsAdmin(p.resigner.PublicKey().KeyID()) {
		return errors.New("--resign-key is not a valid admin once this revocation applies")
	}
	for _, n := range p.keptNodes {
		now, ok := after.Node(n)
		if !ok {
			return fmt.Errorf("--keep-node %s: the node would not be valid after this revocation (see roster show)", n)
		}
		if was, valid := p.r.Node(n); valid && was.KeyID != now.KeyID {
			return fmt.Errorf("--keep-node %s: keeping it would move the node from key %s to %s", n, was.KeyID, now.KeyID)
		}
	}
	if err := p.checkKeptRevocations(plan); err != nil {
		return err
	}
	c := diff(p.r, after, adminKeyIDs(p.snap))
	var unnamed []string
	for _, x := range c.revived {
		if !slices.Contains(p.f.allowRevive, x) {
			unnamed = append(unnamed, describeRevived(after, x))
		}
	}
	if len(unnamed) > 0 {
		return fmt.Errorf("this would make valid again: %s; name each with --allow-revive <id> to go ahead", listed(unnamed))
	}
	for _, x := range p.f.allowRevive {
		if !slices.Contains(c.revived, x) {
			return fmt.Errorf("--allow-revive %s: this revocation does not make %s valid again", x, x)
		}
	}
	if err := p.checkLost(c.lost); err != nil {
		return err
	}
	for _, h := range p.droppedNodes {
		if n, ok := after.Node(h); ok {
			fmt.Fprintf(p.e.stdout, "note: %s stays enrolled (key %s, roles %v): another admin enrolled it too; roster revoke --node takes it out\n",
				h, n.KeyID, n.Record.GetRolesAllowed())
		}
	}
	return p.checkClaims(after)
}

// checkLost refuses a plan that takes out more than the operator decided: a
// node not dropped, or an admin other than the target.
func (p *planner) checkLost(lost []string) error {
	var undecided []string
	for _, x := range lost {
		if id, err := idkey.ParseKeyID(x); err == nil && p.r.IsAdmin(id) {
			if id != p.id {
				undecided = append(undecided, "admin "+x)
			}
			continue
		}
		if !slices.Contains(p.droppedNodes, x) {
			undecided = append(undecided, "node "+x)
		}
	}
	if len(undecided) > 0 {
		return fmt.Errorf("this would also take out %s, which nothing here drops (see roster show)", listed(undecided))
	}
	return nil
}

// describeRevived names an admin by key id and a node by node id and key id.
func describeRevived(after *roster.Roster, x string) string {
	if id, err := idkey.ParseKeyID(x); err == nil && after.IsAdmin(id) {
		return "admin " + x
	}
	if n, ok := after.Node(x); ok {
		return fmt.Sprintf("node %s (key %s)", x, n.KeyID)
	}
	return x
}
