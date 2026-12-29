package main

import (
	"errors"
	"fmt"
	"math"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

func claimDecision(f revokeFlags) decision {
	return decision{"keep-claim", "drop-claim", "keep-all-claims", "drop-all-claims",
		f.keepClaim, f.dropClaim, f.keepAllClaims, f.dropAllClaims}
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
	var hosts []string
	text := ""
	for _, c := range p.r.Claims() {
		if _, valid := after.Node(c.HostNode); !valid || !p.targetClaims(c) {
			continue
		}
		then, ok := after.Claim(c.HostNode)
		if ok && then == c {
			continue
		}
		hosts = append(hosts, c.HostNode)
		text += fmt.Sprintf("  %s has %s; if dropped: %s\n", c.HostNode, describeClaim(c, true), describeClaim(then, ok))
	}
	if len(hosts) == 0 {
		return nil, d.refuseNamed("no host's scheduler depends on a claim of the revoked admin")
	}
	fmt.Fprintf(p.e.stdout, "scheduler claims the revoked admin signed:\n%s", text)
	kept, dropped, err := d.split(hosts, "signed the scheduler claims of these hosts")
	if err != nil {
		return nil, err
	}
	p.keptClaims, p.droppedClaims = kept, dropped
	var out []write
	for _, h := range kept {
		w, err := p.keepClaim(h)
		if err != nil {
			return nil, fmt.Errorf("--keep-claim %s: %w", h, err)
		}
		out = append(out, w)
	}
	return out, nil
}

// targetClaims reports whether the admin being revoked signed a claim for the
// host at the epoch that counts.
func (p *planner) targetClaims(c roster.HostClaim) bool {
	return slices.ContainsFunc(p.snap.Records, func(sr *thalmeshv1.SignedRecord) bool {
		s, ok := idkey.KeyIDFromBytes(sr.GetSignature().GetKeyId())
		var sc thalmeshv1.SchedulerClaim
		return ok && s == p.id && sr.GetType() == thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM &&
			proto.Unmarshal(sr.GetRecord(), &sc) == nil && sc.GetHostNodeId() == c.HostNode && sc.GetEpoch() == c.Epoch
	})
}

// keepClaim signs the host's claim as evaluated now, never a record as found.
func (p *planner) keepClaim(host string) (write, error) {
	c, _ := p.r.Claim(host)
	if c.Conflict {
		return write{}, errors.New("its claims conflict, so there is none to keep; drop it, or write a new claim first (roster claim)")
	}
	if c.Epoch == math.MaxUint64 {
		return write{}, errors.New("it is at the last epoch, so nobody could change it again; drop it and claim the host anew (roster claim)")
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
	}
	return nil
}
