package pairing

import (
	"errors"
	"strings"
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
	"github.com/thalmesh/thalmesh/identity/roster"
)

const scope = "scope-a"

type scopeKeys struct {
	root, admin *idkey.PrivateKey
	records     []*thalmeshv1.SignedRecord
}

func (s *scopeKeys) sign(t *testing.T, k idkey.Signer, typ thalmeshv1.RecordType, m proto.Message) {
	sr, err := roster.Sign(k, typ, m)
	if err != nil {
		t.Fatal(err)
	}
	s.records = append(s.records, sr)
}

func newScope(t *testing.T) *scopeKeys {
	s := &scopeKeys{}
	s.root, _ = idkey.GenerateKey()
	s.admin, _ = idkey.GenerateKey()
	aid := s.admin.PublicKey().KeyID()
	s.sign(t, s.root, thalmeshv1.RecordType_RECORD_TYPE_SCOPE, &thalmeshv1.ScopeRecord{
		Scope: scope, RootPublicKey: s.root.PublicKey().Bytes(), Hubs: []string{"hub-a"}, Version: 1})
	s.sign(t, s.root, thalmeshv1.RecordType_RECORD_TYPE_ADMIN, &thalmeshv1.AdminRecord{
		Scope: scope, AdminPublicKey: s.admin.PublicKey().Bytes(), KeyId: aid[:]})
	hub, _ := idkey.GenerateKey()
	hid := hub.PublicKey().KeyID()
	s.sign(t, s.admin, thalmeshv1.RecordType_RECORD_TYPE_NODE, &thalmeshv1.NodeRecord{
		Scope: scope, NodeId: "hub-a", Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: hub.PublicKey().Bytes(), KeyId: hid[:], Mailbox: "hubmailboxaaaaaaaaaa",
		NatsUser: "U" + strings.Repeat("H", 55), RolesAllowed: []string{"hub"},
		HubLeafUrls: []string{"tls://hub-a.invalid:7422"}})
	return s
}

func (s *scopeKeys) roster(t *testing.T) *roster.Roster {
	r, _ := roster.Load(roster.RootKey{Scope: scope, PublicKey: s.root.PublicKey()}, s.records, 0)
	return r
}

func newRequest(t *testing.T, nodeID string) *thalmeshv1.JoinRequest {
	id, _ := idkey.GenerateKey()
	mb, err := NewMailbox()
	if err != nil || !roster.ValidMailbox(mb) {
		t.Fatalf("mailbox %q: %v", mb, err)
	}
	return &thalmeshv1.JoinRequest{
		Scope: scope, NodeId: nodeID, Kind: thalmeshv1.DeviceKind_DEVICE_KIND_NODE,
		IdentityPublicKey: id.PublicKey().Bytes(), NatsUser: "U" + strings.Repeat("N", 55), Mailbox: mb,
	}
}

// pair runs the flow up to the approver's SAS check.
func pair(t *testing.T, s *scopeKeys) (*Join, *thalmeshv1.JoinRequest) {
	j, err := NewJoin(newRequest(t, "node-a"))
	if err != nil {
		t.Fatal(err)
	}
	a, err := Begin(j.Commitment, s.root.PublicKey().KeyID(), s.admin.PublicKey().KeyID())
	if err != nil {
		t.Fatal(err)
	}
	r, devSAS, err := j.Reveal(a.Challenge)
	if err != nil {
		t.Fatal(err)
	}
	q, apSAS, err := a.Finish(r)
	if err != nil || devSAS != apSAS || len(devSAS) != 6 {
		t.Fatalf("finish: %v, codes %s / %s", err, devSAS, apSAS)
	}
	return j, q
}

func (s *scopeKeys) bundle(t *testing.T, admin *idkey.PrivateKey, q *thalmeshv1.JoinRequest) *thalmeshv1.SignedJoinBundle {
	nr, err := NodeRecord(admin, q, Grant{EnrolledAtUnixMs: 1})
	if err != nil {
		t.Fatal(err)
	}
	b, err := Bundle(admin, s.root.PublicKey(), nr, s.records, "", nil)
	if err != nil {
		t.Fatal(err)
	}
	return b
}

func TestFullFlow(t *testing.T) {
	s := newScope(t)
	j, q := pair(t, s)
	joined, err := j.Complete(s.bundle(t, s.admin, q), 2)
	if err != nil {
		t.Fatal(err)
	}
	if joined.Node.Record.GetNodeId() != "node-a" || len(joined.Hubs) != 1 ||
		joined.Hubs[0].Record.GetHubLeafUrls()[0] != "tls://hub-a.invalid:7422" {
		t.Fatalf("joined: %+v", joined)
	}
}

func TestWrongRevealRefused(t *testing.T) {
	s := newScope(t)
	j, _ := NewJoin(newRequest(t, "node-a"))
	a, _ := Begin(j.Commitment, s.root.PublicKey().KeyID(), s.admin.PublicKey().KeyID())
	other, _ := NewJoin(newRequest(t, "node-a")) // a relay's own request
	if _, _, err := a.Finish(other.Raw); !errors.Is(err, ErrReveal) {
		t.Fatalf("got %v", err)
	}
}

func TestSecondChallengeRefused(t *testing.T) {
	s := newScope(t)
	j, _ := NewJoin(newRequest(t, "node-a"))
	a, _ := Begin(j.Commitment, s.root.PublicKey().KeyID(), s.admin.PublicKey().KeyID())
	if _, _, err := j.Reveal(a.Challenge); err != nil {
		t.Fatal(err)
	}
	if _, _, err := j.Reveal(a.Challenge); err != nil {
		t.Fatalf("same challenge again: %v", err)
	}
	b, _ := Begin(j.Commitment, s.root.PublicKey().KeyID(), s.admin.PublicKey().KeyID())
	if _, _, err := j.Reveal(b.Challenge); !errors.Is(err, ErrSecondChallenge) {
		t.Fatalf("second challenge: %v", err)
	}
}

func TestBundleRefusals(t *testing.T) {
	real, fake := newScope(t), newScope(t)
	other, _ := idkey.GenerateKey()
	cases := map[string]func(j *Join, q *thalmeshv1.JoinRequest) *thalmeshv1.SignedJoinBundle{
		"another root": func(_ *Join, q *thalmeshv1.JoinRequest) *thalmeshv1.SignedJoinBundle {
			return fake.bundle(t, fake.admin, q)
		},
		"signed by another key": func(_ *Join, q *thalmeshv1.JoinRequest) *thalmeshv1.SignedJoinBundle {
			b := real.bundle(t, real.admin, q)
			b.Signature.Value, _ = other.Sign(BundleContext, b.GetBundle())
			return b
		},
		"bundle changed after signing": func(_ *Join, q *thalmeshv1.JoinRequest) *thalmeshv1.SignedJoinBundle {
			b := real.bundle(t, real.admin, q)
			b.Bundle = append(b.Bundle, 0x22, 0x00) // an extra empty hub_urls entry
			return b
		},
		"no hub records": func(_ *Join, q *thalmeshv1.JoinRequest) *thalmeshv1.SignedJoinBundle {
			nr, _ := NodeRecord(real.admin, q, Grant{})
			b, _ := Bundle(real.admin, real.root.PublicKey(), nr, real.records[:2], "", nil)
			return b
		},
		"node record for another key": func(_ *Join, q *thalmeshv1.JoinRequest) *thalmeshv1.SignedJoinBundle {
			q = proto.Clone(q).(*thalmeshv1.JoinRequest)
			q.IdentityPublicKey = other.PublicKey().Bytes()
			return real.bundle(t, real.admin, q)
		},
	}
	for name, mk := range cases {
		j, q := pair(t, real)
		if _, err := j.Complete(mk(j, q), 0); !errors.Is(err, ErrBundle) {
			t.Errorf("%s: accepted (%v)", name, err)
		}
	}
}

func TestCheckRequest(t *testing.T) {
	s := newScope(t)
	r := s.roster(t)
	q := newRequest(t, "hub-a")
	if _, err := CheckRequest(r, q, false); !errors.Is(err, ErrNodeExists) {
		t.Fatalf("existing node id: %v", err)
	}
	old, err := CheckRequest(r, q, true)
	if err != nil || old == nil || old.Record.GetNodeId() != "hub-a" {
		t.Fatalf("re-enrolment: %v", err)
	}
	rv, err := ReEnrolRevocation(s.admin, *old, 5)
	if err != nil {
		t.Fatal(err)
	}
	s.records = append(s.records, rv)
	if !s.roster(t).IsRevoked(old.KeyID) {
		t.Fatal("re-enrolment revocation not valid")
	}
	q.Scope = "scope-b"
	if _, err := CheckRequest(r, q, false); !errors.Is(err, ErrOtherScope) {
		t.Fatalf("other scope: %v", err)
	}
}

func TestCheckRequestRefusesTakenClaims(t *testing.T) {
	s := newScope(t)
	r := s.roster(t)
	hub, _ := r.Node("hub-a")
	copies := map[string]func(q *thalmeshv1.JoinRequest){
		"hub's key":       func(q *thalmeshv1.JoinRequest) { q.IdentityPublicKey = hub.Record.GetIdentityPublicKey() },
		"hub's mailbox":   func(q *thalmeshv1.JoinRequest) { q.Mailbox = hub.Record.GetMailbox() },
		"hub's NATS user": func(q *thalmeshv1.JoinRequest) { q.NatsUser = hub.Record.GetNatsUser() },
	}
	for name, edit := range copies {
		q := newRequest(t, "node-x")
		edit(q)
		if _, err := CheckRequest(r, q, false); !errors.Is(err, ErrClaimTaken) {
			t.Errorf("%s: %v", name, err)
		}
	}
	// A revoked key, mailbox or NATS user stays taken.
	rv, _ := ReEnrolRevocation(s.admin, hub, 5)
	s.records = append(s.records, rv)
	r = s.roster(t)
	q := newRequest(t, "node-y")
	q.Mailbox = hub.Record.GetMailbox()
	if _, err := CheckRequest(r, q, false); !errors.Is(err, ErrClaimTaken) {
		t.Fatalf("revoked mailbox: %v", err)
	}
	// Re-enrolment with the enrolled key is refused.
	s2 := newScope(t)
	h2, _ := s2.roster(t).Node("hub-a")
	same := newRequest(t, "hub-a")
	same.IdentityPublicKey = h2.Record.GetIdentityPublicKey()
	same.Mailbox, same.NatsUser = h2.Record.GetMailbox(), h2.Record.GetNatsUser()
	if _, err := CheckRequest(s2.roster(t), same, true); !errors.Is(err, ErrSameKey) {
		t.Fatalf("same key: %v", err)
	}
}
