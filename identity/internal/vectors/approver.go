package vectors

import (
	"errors"
	"strings"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/pairing"
	"github.com/thalmesh/thalmesh/identity/roster"
)

// ApproverChecks is the approver's request check (contracts 1.7) against
// one roster: verdict "ok", "other_scope", "node_exists", "claim_taken" or
// "same_key".
type ApproverChecks struct {
	RosterRecords []string           `json:"roster_records"`
	Cases         []ApproverCheckVec `json:"cases"`
}

// ApproverCheckVec is one request with its verdict.
type ApproverCheckVec struct {
	Name    string `json:"name"`
	Request string `json:"request"`
	ReEnrol bool   `json:"re_enrol"`
	Verdict string `json:"verdict"`
}

var verdicts = map[error]string{
	nil: "ok", pairing.ErrOtherScope: "other_scope", pairing.ErrNodeExists: "node_exists",
	pairing.ErrClaimTaken: "claim_taken", pairing.ErrSameKey: "same_key",
}

// approverChecks runs pairing.CheckRequest on the healthy scope with app-c
// revoked, and asserts each intended verdict.
func approverChecks() ApproverChecks {
	recs := append(base().list, revocation(Key("admin-1"), Key("app-c"), "app-c"))
	recs[len(recs)-1] = sign(Key("admin-1"), thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
		Scope: Scope, KeyId: keyID(Key("app-c")), NodeId: "app-c", Mailbox: node("app-c", 0).GetMailbox(), NatsUser: node("app-c", 0).GetNatsUser()})
	hub := node("node-a", Now-900, "hub", "assistant")
	hub.PeerNatsUser = "U" + strings.Repeat("P", 55)
	recs[2] = sign(Key("admin-1"), thalmeshv1.RecordType_RECORD_TYPE_NODE, hub)
	recs = append(recs, sign(Key("root"), thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
		Scope: Scope, AdminPublicKey: Key("admin-2").PublicKey().Bytes(), KeyId: keyID(Key("admin-2")),
		NatsUser: "U" + strings.Repeat("M", 55)}))
	peerHub := node("peerhubwwwww", Now-900, "hub")
	peerHub.PeerNatsUser = "U" + strings.Repeat("V", 55)
	recs = append(recs, sign(Key("admin-1"), thalmeshv1.RecordType_RECORD_TYPE_NODE, peerHub))
	// More revocations of app-c's key. The root-signed one is the one the
	// roster shows; what the valid ones before and after it name is taken too.
	// admin-3 is revoked by the root, so what its revocation names is free.
	names := func(signer, letter string) *thalmeshv1.SignedRecord {
		return sign(Key(signer), thalmeshv1.RecordType_RECORD_TYPE_REVOCATION, &thalmeshv1.RevocationRecord{
			Scope: Scope, KeyId: keyID(Key("app-c")), NodeId: "app-c", Mailbox: "mbox" + strings.Repeat(letter, 16),
			NatsUser: "U" + strings.Repeat(strings.ToUpper(letter), 55)})
	}
	recs = append(recs, names("root", "t"), names("admin-1", "k"),
		adminRecord(Key("root"), Key("admin-3")), names("admin-3", "r"), revocation(Key("root"), Key("admin-3"), ""))
	r, _ := roster.Load(roster.RootKey{Scope: Scope, PublicKey: Key("root").PublicKey()}, recs, Now)
	out := ApproverChecks{}
	for _, sr := range recs {
		out.RosterRecords = append(out.RosterRecords, Hex(marshal(sr)))
	}
	fresh := func(id string, f func(q *thalmeshv1.JoinRequest)) *thalmeshv1.JoinRequest {
		q := joinRequest(id)
		q.Mailbox = "mbox" + strings.Repeat("q", 16)
		q.NatsUser = "U" + strings.Repeat("Q", 55)
		q.IdentityPublicKey = Key("fresh " + id).PublicKey().Bytes()
		f(q)
		return q
	}
	nodeA, nodeB, appC := node("node-a", 0), node("node-b", 0), node("app-c", 0)
	cases := []struct {
		name, verdict string
		reEnrol       bool
		q             *thalmeshv1.JoinRequest
	}{
		{"a new node", "ok", false, fresh("node-n", func(*thalmeshv1.JoinRequest) {})},
		{"another scope", "other_scope", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.Scope = "scope-b" })},
		{"an enrolled node id", "node_exists", false, fresh("node-b", func(*thalmeshv1.JoinRequest) {})},
		{"re-enrolment with a new key", "ok", true, fresh("node-b", func(*thalmeshv1.JoinRequest) {})},
		{"re-enrolment with the enrolled key", "same_key", true, fresh("node-b", func(q *thalmeshv1.JoinRequest) {
			q.IdentityPublicKey = nodeB.GetIdentityPublicKey()
		})},
		{"another node's key", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.IdentityPublicKey = nodeA.GetIdentityPublicKey() })},
		{"another node's mailbox", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.Mailbox = nodeA.GetMailbox() })},
		{"another node's NATS user", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.NatsUser = nodeA.GetNatsUser() })},
		{"a revoked key", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.IdentityPublicKey = appC.GetIdentityPublicKey() })},
		{"a revoked mailbox", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.Mailbox = appC.GetMailbox() })},
		{"a revoked NATS user", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.NatsUser = appC.GetNatsUser() })},
		{"a mailbox that the shown revocation names", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.Mailbox = "mbox" + strings.Repeat("t", 16) })},
		{"a NATS user that the shown revocation names", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.NatsUser = "U" + strings.Repeat("T", 55) })},
		{"a mailbox that a revocation after the shown one names", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.Mailbox = "mbox" + strings.Repeat("k", 16) })},
		{"a NATS user that a revocation after the shown one names", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.NatsUser = "U" + strings.Repeat("K", 55) })},
		{"a mailbox and NATS user that only a revoked admin's revocation names", "ok", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) {
			q.Mailbox, q.NatsUser = "mbox"+strings.Repeat("r", 16), "U"+strings.Repeat("R", 55)
		})},
		{"a hub's peer user as NATS user", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.NatsUser = hub.GetPeerNatsUser() })},
		{"an admin's NATS user", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.NatsUser = "U" + strings.Repeat("M", 55) })},
		{"an admin key id as mailbox", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.Mailbox = keyIDHex("admin-2") })},
		{"a peer hub's node id as mailbox", "claim_taken", false, fresh("node-n", func(q *thalmeshv1.JoinRequest) { q.Mailbox = "peerhubwwwww" })},
		{"an admin key id as node id", "claim_taken", false, fresh(keyIDHex("admin-2"), func(*thalmeshv1.JoinRequest) {})},
		{"another node's mailbox as node id", "claim_taken", false, fresh(nodeB.GetMailbox(), func(*thalmeshv1.JoinRequest) {})},
	}
	for _, c := range cases {
		_, err := pairing.CheckRequest(r, c.q, c.reEnrol)
		got, known := verdicts[unwrap(err)]
		if !known || got != c.verdict {
			panic("vectors: approver check " + c.name + ": " + got)
		}
		out.Cases = append(out.Cases, ApproverCheckVec{Name: c.name, Request: Hex(marshal(proto.Clone(c.q))), ReEnrol: c.reEnrol, Verdict: c.verdict})
	}
	return out
}

func unwrap(err error) error {
	for _, e := range []error{pairing.ErrOtherScope, pairing.ErrNodeExists, pairing.ErrClaimTaken, pairing.ErrSameKey} {
		if errors.Is(err, e) {
			return e
		}
	}
	return err
}
