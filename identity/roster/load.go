package roster

import (
	"bytes"
	"fmt"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// SkewMs is the clock skew allowed on created_at (2 minutes).
const SkewMs = 2 * 60 * 1000

// RootKey is a scope's trust anchor, pinned in every node's and app's
// config.
type RootKey struct {
	Scope     string
	PublicKey idkey.PublicKey
}

// Rejected is a record Load did not use, with the rule it broke
// (SPEC.md 3.2). Index is its position in Load's input.
type Rejected struct {
	Index  int
	Type   thalmeshv1.RecordType
	Rule   string
	Reason string
}

// parsed is one input record after decoding (rule R1).
type parsed struct {
	index  int
	sr     *thalmeshv1.SignedRecord
	signer idkey.KeyID
	msg    proto.Message
}

// loader carries Load's state through its passes.
type loader struct {
	root      RootKey
	nowMs     int64
	rejected  []Rejected
	byType    map[thalmeshv1.RecordType][]parsed
	r         *Roster
	revokedBy map[idkey.KeyID]revocation
	// fieldAdmins: the admins V4 matches node records against.
	fieldAdmins map[idkey.KeyID]adminKey
}

func (l *loader) reject(p parsed, rule, format string, args ...any) {
	l.rejected = append(l.rejected, Rejected{Index: p.index, Type: p.sr.GetType(), Rule: rule, Reason: fmt.Sprintf(format, args...)})
}

// Load verifies records against root and builds the scope's roster at time
// nowMs. Records that fail a rule are left out and listed; the rest stand
// on their own, so one bad record never hides a good one. The passes run in
// the order of SPEC.md 3.2: scope, admins, revocations, nodes, epoch keys,
// scheduler claims.
func Load(root RootKey, records []*thalmeshv1.SignedRecord, nowMs int64) (*Roster, []Rejected) {
	l := &loader{root: root, nowMs: nowMs, byType: map[thalmeshv1.RecordType][]parsed{}, r: newRoster(root),
		revokedBy: map[idkey.KeyID]revocation{}}
	for i, sr := range records {
		l.decode(i, sr)
	}
	l.scopePass()
	candidates := l.adminPass()
	l.r.known = candidates
	l.revocationPass(candidates)
	for id, a := range candidates {
		if l.r.revoked[id] == nil {
			l.r.admins[id] = a
		}
	}
	l.nodePass()
	l.epochPass()
	l.claimPass()
	return l.r, l.rejected
}

// decode applies R1: a known type, a known signature algorithm with a
// 16-byte key id, a record that parses, and the anchor's scope.
func (l *loader) decode(i int, sr *thalmeshv1.SignedRecord) {
	p := parsed{index: i, sr: sr}
	var signerOK bool
	p.signer, signerOK = signerID(sr)
	p.msg = newRecord(sr.GetType())
	switch {
	case p.msg == nil:
		l.reject(p, "R1", "unknown record type %d", sr.GetType())
	case !signerOK:
		l.reject(p, "R1", "unknown signature algorithm or bad key id")
	case proto.Unmarshal(sr.GetRecord(), p.msg) != nil:
		l.reject(p, "R1", "record does not parse")
	case recordScope(p.msg) != l.root.Scope:
		l.reject(p, "R1", "scope %q is not %q", recordScope(p.msg), l.root.Scope)
	default:
		l.byType[sr.GetType()] = append(l.byType[sr.GetType()], p)
	}
}

func newRecord(t thalmeshv1.RecordType) proto.Message {
	switch t {
	case thalmeshv1.RecordType_RECORD_TYPE_SCOPE:
		return &thalmeshv1.ScopeRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_ADMIN:
		return &thalmeshv1.AdminRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_NODE:
		return &thalmeshv1.NodeRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_EPOCH_KEY:
		return &thalmeshv1.EpochKeyRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_REVOCATION:
		return &thalmeshv1.RevocationRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_LEASE:
		return &thalmeshv1.LeaseRecord{}
	case thalmeshv1.RecordType_RECORD_TYPE_SCHEDULER_CLAIM:
		return &thalmeshv1.SchedulerClaim{}
	}
	return nil
}

func recordScope(m proto.Message) string {
	if s, ok := m.(interface{ GetScope() string }); ok {
		return s.GetScope()
	}
	return ""
}

// scopePass applies S1-S4 and keeps the highest valid version.
func (l *loader) scopePass() {
	var valid []parsed
	for _, p := range l.byType[thalmeshv1.RecordType_RECORD_TYPE_SCOPE] {
		s := p.msg.(*thalmeshv1.ScopeRecord)
		switch {
		case !verifiedBy(p.sr, l.root.PublicKey):
			l.reject(p, "S1", "not signed by the scope root")
		case !bytes.Equal(s.GetRootPublicKey(), l.root.PublicKey.Bytes()):
			l.reject(p, "S2", "root_public_key is not the pinned root")
		case !allNodeIDs(s.GetHubs()):
			l.reject(p, "S3", "hubs holds a bad node id")
		default:
			valid = append(valid, p)
		}
	}
	for len(valid) > 0 {
		best, rest := highestScope(valid)
		if len(best) == 1 {
			l.r.scopeRecord = best[0].msg.(*thalmeshv1.ScopeRecord)
			for _, p := range rest {
				l.reject(p, "S4", "superseded by version %d", l.r.scopeRecord.GetVersion())
			}
			return
		}
		for _, p := range best {
			l.reject(p, "S4", "two different scope records with version %d", p.msg.(*thalmeshv1.ScopeRecord).GetVersion())
		}
		valid = rest
	}
}

// highestScope splits valid into the distinct records of the highest
// version and the rest. Byte-identical copies count once.
func highestScope(valid []parsed) (best, rest []parsed) {
	var top uint64
	for _, p := range valid {
		top = max(top, p.msg.(*thalmeshv1.ScopeRecord).GetVersion())
	}
	for _, p := range valid {
		if p.msg.(*thalmeshv1.ScopeRecord).GetVersion() != top {
			rest = append(rest, p)
			continue
		}
		dup := false
		for _, b := range best {
			dup = dup || bytes.Equal(b.sr.GetRecord(), p.sr.GetRecord())
		}
		if !dup {
			best = append(best, p)
		}
	}
	return best, rest
}

func allNodeIDs(ids []string) bool {
	for _, id := range ids {
		if !ValidNodeID(id) {
			return false
		}
	}
	return true
}
