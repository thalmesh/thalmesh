package vectors

import (
	"fmt"
	"slices"
	"sort"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/roster"
)

// RosterFile is testdata/roster/roster.json.
type RosterFile struct {
	Description   string       `json:"description"`
	Scope         string       `json:"scope"`
	RootPublicKey string       `json:"root_public_key"`
	NowUnixMs     int64        `json:"now_unix_ms"`
	Cases         []RosterCase `json:"cases"`
}

// RosterCase is one Load: its records (serialized SignedRecords) and what a
// correct implementation must conclude.
type RosterCase struct {
	Name    string       `json:"name"`
	Records []string     `json:"records"`
	Expect  RosterExpect `json:"expect"`
}

// RosterExpect is the verdict of one Load.
type RosterExpect struct {
	// Rejected lists every record left out, by input index, with its rule
	// (SPEC.md 3.2), sorted by index.
	Rejected []RejectedRecord `json:"rejected"`
	// ScopeVersion is the version of the valid scope record, 0 if none.
	ScopeVersion uint64 `json:"scope_version"`
	// Admins are the valid admin key ids, sorted.
	Admins []string `json:"admins"`
	// Nodes are the valid nodes, sorted by node id.
	Nodes []NodeExpect `json:"nodes"`
	// Hubs are the valid hub node ids in ScopeRecord order.
	Hubs []string `json:"hubs"`
	// Revoked are the revoked key ids, sorted.
	Revoked []string `json:"revoked"`
	// RevocationRecords are the revocation records the roster shows, one
	// per revoked key, sorted by key id (the deterministic choice among
	// several valid ones, SPEC 2.1).
	RevocationRecords []RevocationExpect `json:"revocation_records"`
	// CurrentEpochKeys maps node id to its current epoch_key_id.
	CurrentEpochKeys map[string]string `json:"current_epoch_keys"`
	// Claims are the scheduler claims, sorted by host.
	Claims []ClaimExpect `json:"claims"`
	// Leases are lease records checked with VerifyLease against this roster.
	Leases []LeaseExpect `json:"leases,omitempty"`
}

// RevocationExpect is the revocation shown for one key.
type RevocationExpect struct {
	KeyID    string `json:"key_id"`
	NodeID   string `json:"node_id"`
	NATSUser string `json:"nats_user"`
	Mailbox  string `json:"mailbox"`
}

// RejectedRecord is one rejection.
type RejectedRecord struct {
	Index int    `json:"index"`
	Rule  string `json:"rule"`
}

// NodeExpect is one valid node.
type NodeExpect struct {
	NodeID string `json:"node_id"`
	KeyID  string `json:"key_id"`
}

// ClaimExpect is the scheduler claim of one host.
type ClaimExpect struct {
	HostNode      string `json:"host_node"`
	SchedulerRole string `json:"scheduler_role"`
	Epoch         uint64 `json:"epoch"`
	Conflict      bool   `json:"conflict"`
}

// LeaseExpect is one lease record and whether it is valid.
type LeaseExpect struct {
	Record string `json:"record"`
	Valid  bool   `json:"valid"`
}

// recs collects a case's records with the rule each bad one must break.
type recs struct {
	list   []*thalmeshv1.SignedRecord
	intend map[int]string
	leases []*thalmeshv1.SignedRecord
}

func (r *recs) add(sr *thalmeshv1.SignedRecord) *recs { r.list = append(r.list, sr); return r }

func (r *recs) bad(rule string, sr *thalmeshv1.SignedRecord) *recs {
	if r.intend == nil {
		r.intend = map[int]string{}
	}
	r.intend[len(r.list)] = rule
	return r.add(sr)
}

// base is a healthy scope: root, one admin, hub node-a, node-b, app-c with
// two epoch keys for node-a (the newer is current) and one for node-b.
func base() *recs {
	root, admin := Key("root"), Key("admin-1")
	r := &recs{}
	r.add(scopeRecord(1, "node-a"))
	r.add(adminRecord(root, admin))
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-a", Now-900, "hub", "assistant")))
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, node("node-b", Now-900)))
	app := node("app-c", Now-900)
	app.Kind = thalmeshv1.DeviceKind_DEVICE_KIND_APP
	r.add(sign(admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, app))
	r.add(epochRecord("node-a", EpochKey("node-a-1", Now-3*86_400_000)))
	r.add(highS(epochRecord("node-a", EpochKey("node-a-2", Now-86_400_000))))
	r.add(epochRecord("node-b", EpochKey("node-b-1", Now-60_000)))
	return r
}

// highS replaces a record's signature s with n - s, which verifiers accept.
func highS(sr *thalmeshv1.SignedRecord) *thalmeshv1.SignedRecord {
	sr = proto.Clone(sr).(*thalmeshv1.SignedRecord)
	sr.Signature.Value = highSBytes(sr.GetSignature().GetValue())
	return sr
}

// RosterVectors builds the roster file, checking that every bad record is
// rejected under the rule it was made to break.
func RosterVectors() RosterFile {
	f := RosterFile{
		Description:   "roster.Load cases (SPEC.md section 3). records are serialized thalmesh.v1.SignedRecord, hex.",
		Scope:         Scope,
		RootPublicKey: Hex(Key("root").PublicKey().Bytes()),
		NowUnixMs:     Now,
	}
	for _, c := range []struct {
		name string
		r    *recs
	}{
		{"healthy scope, one epoch key signed with high S", base()},
		{"one record per rule", everyRule()},
		{"revoked node", revokedNode()},
		{"revoked admin, survivors re-signed", revokedAdmin()},
		{"scope versions and a conflict", scopeVersions()},
		{"re-enrolment after revocation", reEnrolment()},
		{"an admin revokes another admin", adminRevokesAdmin()},
		{"two admins revoke each other", adminsRevokeEachOther()},
		{"two admins revoke each other, other order", adminsRevokeEachOtherReversed()},
		{"two enrolments of one node at the same time", enrolmentTie()},
		{"several revocations of one key", severalRevocations()},
		{"revocation next to a node record with a malformed key id", malformedKeyID()},
		{"the root revokes the admin that revoked another admin", rootRevokesTheRevoker()},
		{"a chain of admin revocations", revocationChain()},
		{"a node revocation by a root-revoked admin", nodeRevocationByRootRevokedAdmin()},
		{"hub peer users", peerUsers()},
		{"admin records: NATS user rules and duplicates", adminRecords()},
		{"admin records: the newest kept, a tie on bytes, a reused NATS user, a peer user on an admin's user", adminChoice()},
		{"a node mailbox equal to an admin key id", adminMailbox()},
		{"only a counting root revocation frees an admin's NATS user", rootRevocationMustCount()},
		{"one inbox namespace: mailboxes, admin key ids, peer hubs' node ids", inboxNamespace()},
		{"scheduler claims", schedulerClaims()},
		{"scheduler claims in any order, 64-bit epochs, a role against no role", claimOrder()},
		{"scheduler claims of a revoked admin and a revoked host", claimsAfterRevocation()},
		{"a revoked key that no node record carries", revokedWithoutNodeRecord()},
		{"revocation and node record of one key with different fields", revokedThenEnrolledOtherwise("admin-1")},
		{"root revocation and node record of one key with different fields", revokedThenEnrolledOtherwise("root")},
		{"revocation and node record of one key, the record by a revoked admin", revokedThenEnrolledByARevokedAdmin()},
		{"revocation of an admin key and a node record of that key", revokedAdminSignsForItsKey()},
		{"a revocation that names another node revokes its own key alone", revocationNamesAnotherNode()},
	} {
		f.Cases = append(f.Cases, buildCase(c.name, c.r))
	}
	return f
}

func buildCase(name string, r *recs) RosterCase {
	rs, rejected := roster.Load(roster.RootKey{Scope: Scope, PublicKey: Key("root").PublicKey()}, r.list, Now)
	c := RosterCase{Name: name, Expect: expectOf(rs, rejected)}
	for _, sr := range r.list {
		c.Records = append(c.Records, Hex(marshal(sr)))
	}
	got := map[int]string{}
	for _, x := range c.Expect.Rejected {
		got[x.Index] = x.Rule
	}
	for i, rule := range r.intend {
		if got[i] != rule {
			panic(fmt.Sprintf("vectors: case %q record %d: rule %q, intended %q", name, i, got[i], rule))
		}
	}
	for _, l := range r.leases {
		_, err := rs.VerifyLease(l)
		c.Expect.Leases = append(c.Expect.Leases, LeaseExpect{Record: Hex(marshal(l)), Valid: err == nil})
	}
	return c
}

func expectOf(rs *roster.Roster, rejected []roster.Rejected) RosterExpect {
	e := RosterExpect{CurrentEpochKeys: map[string]string{}, Admins: []string{}, Revoked: []string{}, Hubs: []string{},
		Nodes: []NodeExpect{}, RevocationRecords: []RevocationExpect{}, Claims: []ClaimExpect{}}
	for _, x := range rejected {
		e.Rejected = append(e.Rejected, RejectedRecord{Index: x.Index, Rule: x.Rule})
	}
	sort.Slice(e.Rejected, func(i, j int) bool { return e.Rejected[i].Index < e.Rejected[j].Index })
	if e.Rejected == nil {
		e.Rejected = []RejectedRecord{}
	}
	e.ScopeVersion = rs.ScopeRecord().GetVersion()
	for _, n := range rs.Nodes() {
		e.Nodes = append(e.Nodes, NodeExpect{NodeID: n.Record.GetNodeId(), KeyID: n.KeyID.String()})
		if k, ok := rs.CurrentEpochKey(n.Record.GetNodeId()); ok {
			e.CurrentEpochKeys[n.Record.GetNodeId()] = k.EpochKeyID.String()
		}
	}
	for _, h := range rs.Hubs() {
		e.Hubs = append(e.Hubs, h.Record.GetNodeId())
	}
	for _, c := range rs.Claims() {
		e.Claims = append(e.Claims, ClaimExpect{HostNode: c.HostNode, SchedulerRole: c.SchedulerRole, Epoch: c.Epoch, Conflict: c.Conflict})
	}
	for _, rv := range rs.Revocations() {
		e.Revoked = append(e.Revoked, Hex(rv.GetKeyId()))
		e.RevocationRecords = append(e.RevocationRecords, RevocationExpect{
			KeyID: Hex(rv.GetKeyId()), NodeID: rv.GetNodeId(), NATSUser: rv.GetNatsUser(), Mailbox: rv.GetMailbox()})
	}
	for _, name := range []string{"admin-1", "admin-2", "admin-3", "admin-4", "admin-5", "node-a"} {
		if id := Key(name).PublicKey().KeyID(); rs.IsAdmin(id) {
			e.Admins = append(e.Admins, id.String())
		}
	}
	slices.Sort(e.Admins)
	return e
}
