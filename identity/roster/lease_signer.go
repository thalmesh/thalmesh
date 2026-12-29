package roster

import (
	"errors"
	"math"
	"slices"
	"sync"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// Errors of LeaseSigner.Sign.
var (
	ErrLeaseScope  = errors.New("roster: lease for another scope")
	ErrLeaseHolder = errors.New("roster: lease names another holder")
	ErrLeaseRole   = errors.New("roster: role not allowed for this node")
	ErrLeaseSelf   = errors.New("roster: this node is not valid in the roster with this key")
	ErrLeaseEpoch  = errors.New("roster: lease epoch must be at least 1")
	ErrLeaseClock  = errors.New("roster: clock gives no positive time")
	ErrLeaseAhead  = errors.New("roster: renewed_at would run more than 2 minutes ahead of the clock")
)

// LeaseSigner signs LeaseRecords for one node of one scope and nothing else
// (contracts 3.3): it is what the node agent answers local.v1.ctl.lease.sign
// with. It signs only RECORD_TYPE_LEASE, only with its own scope and node id
// as holder, only for a role the node's valid NodeRecord allows, and it sets
// renewed_at_unix_ms from its own clock. Who may ask (the local user hub) is
// the agent's check.
type LeaseSigner struct {
	mu     sync.Mutex
	signer idkey.Signer
	scope  string
	nodeID string
	now    func() int64
	// last is role -> the last renewed_at signed, in memory only: a restarted
	// agent starts again from its clock, which the hubs' strictly-greater
	// renewal check tolerates as long as the clock moved on.
	last map[string]int64
}

// NewLeaseSigner binds a signer to its node; now returns unix milliseconds.
func NewLeaseSigner(signer idkey.Signer, scope, nodeID string, now func() int64) *LeaseSigner {
	return &LeaseSigner{signer: signer, scope: scope, nodeID: nodeID, now: now, last: map[string]int64{}}
}

// Sign checks req against the current roster of the scope and returns the
// signed record. Only scope, role, holder_node and epoch are taken from req;
// the epoch must be at least 1 (contracts 3.3: the first epoch is 1).
// renewed_at_unix_ms is the signer's clock, but never at or below the last
// one this signer signed for the role (max(now, last+1)), so a clock that
// steps back does not make a renewal look stale; a clock at or below 0 is
// refused.
func (s *LeaseSigner) Sign(req *thalmeshv1.LeaseRecord, r *Roster) (*thalmeshv1.SignedRecord, error) {
	switch {
	case req.GetScope() != s.scope || r.Scope() != s.scope:
		return nil, ErrLeaseScope
	case req.GetHolderNode() != s.nodeID:
		return nil, ErrLeaseHolder
	}
	self, ok := r.Node(s.nodeID)
	if !ok || self.KeyID != s.signer.PublicKey().KeyID() {
		return nil, ErrLeaseSelf
	}
	if !ValidRole(req.GetRole()) || !slices.Contains(self.Record.GetRolesAllowed(), req.GetRole()) {
		return nil, ErrLeaseRole
	}
	if req.GetEpoch() < 1 {
		return nil, ErrLeaseEpoch
	}
	// Held across sign and verify: last advances only for a lease that is
	// handed out, and two renewals of one role never share a time.
	s.mu.Lock()
	defer s.mu.Unlock()
	at, err := s.renewedAt(req.GetRole())
	if err != nil {
		return nil, err
	}
	lease := &thalmeshv1.LeaseRecord{
		Scope: s.scope, Role: req.GetRole(), HolderNode: s.nodeID,
		Epoch: req.GetEpoch(), RenewedAtUnixMs: at,
	}
	sr, err := Sign(s.signer, thalmeshv1.RecordType_RECORD_TYPE_LEASE, lease)
	if err != nil {
		return nil, err
	}
	// The result must pass the verifier every reader runs.
	if _, err := r.VerifyLease(sr); err != nil {
		return nil, err
	}
	s.last[req.GetRole()] = at
	return sr, nil
}

// renewedAt returns max(now, last+1) for the role; Sign records it once
// the lease is signed and verified. It refuses once that would be more than
// SkewMs ahead of the clock (a burst of requests), because the hubs refuse
// a renewal that far in the future. The caller holds s.mu.
func (s *LeaseSigner) renewedAt(role string) (int64, error) {
	now := s.now()
	if now <= 0 || now > math.MaxInt64-SkewMs {
		return 0, ErrLeaseClock
	}
	at := now
	if last := s.last[role]; last >= now {
		at = last + 1
	}
	if at > now+SkewMs {
		return 0, ErrLeaseAhead
	}
	return at, nil
}
