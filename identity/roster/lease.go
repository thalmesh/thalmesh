package roster

import (
	"errors"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"
)

// ErrLease reports a LeaseRecord that is not valid in this roster.
var ErrLease = errors.New("roster: lease record not valid")

// VerifyLease checks a LeaseRecord (contracts 3.3): signed by the identity
// key of the valid node it names as holder, in this scope, for a role that
// node's record allows. Which lease wins (epoch, renewal age) is the hub
// service's protocol.
func (r *Roster) VerifyLease(sr *thalmeshv1.SignedRecord) (*thalmeshv1.LeaseRecord, error) {
	if sr.GetType() != thalmeshv1.RecordType_RECORD_TYPE_LEASE {
		return nil, ErrLease
	}
	var l thalmeshv1.LeaseRecord
	if proto.Unmarshal(sr.GetRecord(), &l) != nil || l.GetScope() != r.Scope() {
		return nil, ErrLease
	}
	node, ok := r.nodes[l.GetHolderNode()]
	if !ok || !verifiedBy(sr, node.PublicKey) || !slices.Contains(node.Record.GetRolesAllowed(), l.GetRole()) {
		return nil, ErrLease
	}
	return &l, nil
}
