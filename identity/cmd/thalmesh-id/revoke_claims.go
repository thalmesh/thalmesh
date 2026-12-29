package main

import (
	"errors"
	"fmt"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

func claimDecision(f revokeFlags) decision {
	return decision{"keep-claim", "drop-claim", "", "drop-all-claims",
		f.keepClaim, f.dropClaim, false, f.dropAllClaims}
}

// claimID names a claim by its content, host=role@epoch ("-" for no
// scheduler). The operator decides on what an earlier run showed, and the
// admin being revoked may write a new claim in between: that one must not be
// signed by an honest admin on an answer given for another. So there is also
// no flag that keeps every claim.
func claimID(c roster.HostClaim) string {
	role := c.SchedulerRole
	switch {
	case c.Conflict:
		role = "CONFLICT" // upper case, so no role
	case role == "":
		role = "-"
	}
	return fmt.Sprintf("%s=%s@%d", c.HostNode, role, c.Epoch)
}

// decideClaims re-signs, with the re-signing admin, the revoked admin's
// scheduler claims that the operator keeps; dropped ones lapse, and the host
// then follows what the other admins' claims say, which may be an older one
// (C1, C4). plan holds every other planned write, so a host that is dropped
// has nothing left to decide. Only hosts whose claim would change are asked
// about. A kept claim keeps its role and epoch: for the host nothing happened.
func decideClaims(p *planner, plan []write) ([]write, error) {
	d := claimDecision(p.f)
	after := evaluate(p.root, p.snap, plan, p.now)
	var ids []string
	byID := map[string]roster.HostClaim{}
	text := ""
	for _, c := range p.r.Claims() {
		if _, valid := after.Node(c.HostNode); !valid || !p.targetClaims(c) {
			continue
		}
		then, ok := after.Claim(c.HostNode)
		if ok && then == c { // also after a stop: the re-signing admin has it already
			fmt.Fprintf(p.e.stdout, "note: %s keeps %s, which another admin signed too (change it with roster claim)\n", c.HostNode, describeClaim(c, true))
			continue
		}
		id := claimID(c)
		ids, byID[id] = append(ids, id), c
		text += fmt.Sprintf("  %s: %s has %s; if dropped: %s\n", id, c.HostNode, describeClaim(c, true), describeClaim(then, ok))
	}
	if len(ids) == 0 {
		return nil, d.refuseNamed("no host's scheduler depends on a claim of the revoked admin")
	}
	fmt.Fprintf(p.e.stdout, "scheduler claims the revoked admin signed:\n%s", text)
	kept, dropped, err := d.split(ids, "signed these scheduler claims")
	if err != nil {
		return nil, err
	}
	for _, id := range dropped {
		p.droppedClaims = append(p.droppedClaims, byID[id].HostNode)
	}
	var out []write
	for _, id := range kept {
		w, err := p.keepClaim(byID[id])
		if err != nil {
			return nil, fmt.Errorf("--keep-claim %s: %w", id, err)
		}
		p.keptClaims = append(p.keptClaims, byID[id].HostNode)
		out = append(out, w)
	}
	return out, nil
}

// targetClaims reports whether the admin being revoked signed the claim that
// counts for the host, or took part in its conflict.
func (p *planner) targetClaims(c roster.HostClaim) bool {
	top, ok := p.targetTop(c.HostNode)
	return ok && top.Epoch == c.Epoch && (c.Conflict || top.SchedulerRole == c.SchedulerRole)
}

// targetTop is the highest claim the admin being revoked signed for host.
func (p *planner) targetTop(host string) (top roster.HostClaim, ok bool) {
	for _, sr := range p.snap.Records {
		var c thalmeshv1.SchedulerClaim
		if s, known := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId()); !known || s != p.id ||
			sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM || proto.Unmarshal(sr.GetRecord(), &c) != nil {
			continue
		}
		if c.GetHostNodeId() == host && c.GetEpoch() > top.Epoch {
			top, ok = roster.HostClaim{HostNode: host, SchedulerRole: c.GetSchedulerRole(), Epoch: c.GetEpoch()}, true
		}
	}
	return top, ok
}

// keepClaim signs the host's claim as evaluated now, never a record as found.
func (p *planner) keepClaim(c roster.HostClaim) (write, error) {
	if c.Conflict {
		return write{}, errors.New("its claims conflict, so there is none to keep; drop it, or write a new claim first (roster claim)")
	}
	if c.Epoch >= highEpoch {
		return write{}, errors.New("its epoch is one that honest use never reaches, and an honest admin should not sign it; drop it and claim the host anew (roster claim)")
	}
	k, err := p.resign()
	if err != nil {
		return write{}, err
	}
	w, err := claimWrite(k, p.root.Scope, c, p.now)
	if err != nil {
		return write{}, err
	}
	if i := slices.Index(p.snap.Keys, w.key); i >= 0 && claimEpoch(p.snap.Records[i]) > c.Epoch {
		return write{}, errors.New("the re-signing admin has signed a higher claim for this host, which hubs would keep instead")
	}
	return w, nil
}

// checkClaims refuses a kept claim that would not count as before, and names
// every other host whose scheduler changes without a decision above (an admin
// or a node that becomes valid again brings its claims with it).
func (p *planner) checkClaims(after *roster.Roster) error {
	for _, h := range p.keptClaims {
		was, _ := p.r.Claim(h)
		if now, ok := after.Claim(h); !ok || now != was {
			return fmt.Errorf("--keep-claim %s: the host would have %s after this revocation, not %s", h, describeClaim(now, ok), describeClaim(was, true))
		}
	}
	for _, n := range after.Nodes() {
		h := n.Record.GetNodeId()
		was, had := p.r.Claim(h)
		now, has := after.Claim(h)
		if (was != now || had != has) && !slices.Contains(p.droppedClaims, h) {
			fmt.Fprintf(p.e.stdout, "note: %s now has %s (before: %s)\n", h, describeClaim(now, has), describeClaim(was, had))
		}
		_, valid := p.r.Node(h)
		if top, ok := p.targetTop(h); ok && !valid && top.Epoch > now.Epoch { // nothing was asked about it
			fmt.Fprintf(p.e.stdout, "note: %s is valid again, but the revoked admin's claim for it (%s) lapses (claim it anew with roster claim)\n", h, describeClaim(top, true))
		}
	}
	return nil
}
