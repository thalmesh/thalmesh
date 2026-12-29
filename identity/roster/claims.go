package roster

import (
	"cmp"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
)

// HostClaim is the scheduler claim the roster holds for one host.
type HostClaim struct {
	HostNode string
	// SchedulerRole is the one role the host follows; empty: none, because
	// the claim says so or because of a conflict.
	SchedulerRole string
	Epoch         uint64
	// Conflict: valid claims at this epoch, the highest, name different
	// roles. The host follows none until a higher epoch.
	Conflict bool
}

// Claim returns the claim of a valid host. False means that there is none,
// which counts like a claim without a role.
func (r *Roster) Claim(hostNode string) (HostClaim, bool) {
	c, ok := r.claims[hostNode]
	return c, ok
}

// Claims returns every host's claim, ordered by node id.
func (r *Roster) Claims() []HostClaim {
	out := make([]HostClaim, 0, len(r.claims))
	for _, c := range r.claims {
		out = append(out, c)
	}
	slices.SortFunc(out, func(a, b HostClaim) int { return cmp.Compare(a.HostNode, b.HostNode) })
	return out
}

// claimPass applies C1-C3 per record, then C4 across the claims of a host.
func (l *loader) claimPass() {
	byHost := map[string][]parsed{}
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM] {
		c := p.msg.(*thalmeshv1.SchedulerClaim)
		admin, isAdmin := l.r.admins[p.signer]
		_, isNode := l.r.nodes[c.GetHostNodeId()]
		switch {
		case !isAdmin || !verifiedBy(p.sr, admin.pub):
			l.reject(p, "C1", "not signed by a valid admin")
		case !ClaimFieldsOK(c):
			l.reject(p, "C2", "bad fields")
		case !isNode:
			l.reject(p, "C3", "%q is not a valid node", c.GetHostNodeId())
		default:
			byHost[c.GetHostNodeId()] = append(byHost[c.GetHostNodeId()], p)
		}
	}
	for host, claims := range byHost {
		l.r.claims[host] = l.resolveClaims(host, claims)
	}
}

// resolveClaims applies C4: the highest epoch wins. Claims at that epoch that
// name different roles are all rejected, and the host follows nobody: falling
// back to a lower epoch could bring back a scheduler that was replaced.
func (l *loader) resolveClaims(host string, claims []parsed) HostClaim {
	out := HostClaim{HostNode: host}
	for _, p := range claims {
		out.Epoch = max(out.Epoch, p.msg.(*thalmeshv1.SchedulerClaim).GetEpoch())
	}
	roles := map[string]bool{}
	var top []parsed
	for _, p := range claims {
		c := p.msg.(*thalmeshv1.SchedulerClaim)
		if c.GetEpoch() != out.Epoch {
			l.reject(p, "C4", "superseded by epoch %d", out.Epoch)
			continue
		}
		top = append(top, p)
		roles[c.GetSchedulerRole()] = true
	}
	if len(roles) == 1 {
		out.SchedulerRole = top[0].msg.(*thalmeshv1.SchedulerClaim).GetSchedulerRole()
		return out
	}
	out.Conflict = true
	for _, p := range top {
		l.reject(p, "C4", "claims at epoch %d name different roles for %s", out.Epoch, host)
	}
	return out
}

// ClaimFieldsOK checks a SchedulerClaim's own fields (rule C2).
func ClaimFieldsOK(c *thalmeshv1.SchedulerClaim) bool {
	return ValidNodeID(c.GetHostNodeId()) && c.GetEpoch() > 0 &&
		(c.GetSchedulerRole() == "" || ValidRole(c.GetSchedulerRole()))
}
