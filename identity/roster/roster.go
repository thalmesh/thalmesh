package roster

import (
	"bytes"
	"crypto/ecdh"
	"crypto/hpke"
	"slices"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"

	"github.com/thalmesh/thalmesh/identity/idkey"
)

// Roster is the verified view of one scope's records. It is read-only; a
// change in the ROSTER bucket means a new Load.
type Roster struct {
	root        RootKey
	scopeRecord *thalmeshv1.ScopeRecord
	admins      map[idkey.KeyID]adminKey
	known       map[idkey.KeyID]adminKey
	revoked     map[idkey.KeyID]*thalmeshv1.RevocationRecord
	named       map[string]bool // "u:" NATS users and "m:" mailboxes that valid revocations name
	nodes       map[string]NodeView
	byKey       map[idkey.KeyID]string
	epochs      map[string]EpochKey
	claims      map[string]HostClaim
}

type adminKey struct {
	record *thalmeshv1.AdminRecord
	pub    idkey.PublicKey
}

// NodeView is a valid, unrevoked NodeRecord with its parsed key.
type NodeView struct {
	Record    *thalmeshv1.NodeRecord
	KeyID     idkey.KeyID
	PublicKey idkey.PublicKey
}

// EpochKey is a node's current epoch key from a valid EpochKeyRecord.
type EpochKey struct {
	NodeID          string
	EpochKeyID      idkey.KeyID
	PublicKey       []byte
	CreatedAtUnixMs int64
}

func newRoster(root RootKey) *Roster {
	return &Roster{
		root:    root,
		admins:  map[idkey.KeyID]adminKey{},
		revoked: map[idkey.KeyID]*thalmeshv1.RevocationRecord{},
		named:   map[string]bool{},
		nodes:   map[string]NodeView{},
		byKey:   map[idkey.KeyID]string{},
		epochs:  map[string]EpochKey{},
		claims:  map[string]HostClaim{},
	}
}

func (r *Roster) addNode(n *thalmeshv1.NodeRecord) {
	pub, _ := idkey.ParsePublicKey(n.GetIdentityPublicKey())
	v := NodeView{Record: proto.Clone(n).(*thalmeshv1.NodeRecord), KeyID: pub.KeyID(), PublicKey: pub}
	r.nodes[n.GetNodeId()] = v
	r.byKey[v.KeyID] = n.GetNodeId()
}

// epochKeyOK checks E2: a valid DHKEM(P-256) public key whose id matches.
func epochKeyOK(e *thalmeshv1.EpochKeyRecord) bool {
	if _, err := hpke.DHKEM(ecdh.P256()).NewPublicKey(e.GetPublicKey()); err != nil {
		return false
	}
	id := idkey.DeriveKeyID(idkey.EpochKeyIDContext, e.GetPublicKey())
	return bytes.Equal(id[:], e.GetEpochKeyId())
}

// offerEpochKey keeps the newer of e and the node's current key. Equal
// created_at: the greater epoch_key_id, so every reader picks the same one.
func (r *Roster) offerEpochKey(e *thalmeshv1.EpochKeyRecord) {
	id, _ := idkey.KeyIDFromBytes(e.GetEpochKeyId())
	cur, ok := r.epochs[e.GetNodeId()]
	if ok && (cur.CreatedAtUnixMs > e.GetCreatedAtUnixMs() ||
		cur.CreatedAtUnixMs == e.GetCreatedAtUnixMs() && bytes.Compare(cur.EpochKeyID[:], id[:]) >= 0) {
		return
	}
	r.epochs[e.GetNodeId()] = EpochKey{
		NodeID:          e.GetNodeId(),
		EpochKeyID:      id,
		PublicKey:       slices.Clone(e.GetPublicKey()),
		CreatedAtUnixMs: e.GetCreatedAtUnixMs(),
	}
}

// Scope returns the scope id.
func (r *Roster) Scope() string { return r.root.Scope }

// ScopeRecord returns the valid scope record of the highest version, or nil.
func (r *Roster) ScopeRecord() *thalmeshv1.ScopeRecord { return r.scopeRecord }

// Node returns the valid, unrevoked node with id.
func (r *Roster) Node(id string) (NodeView, bool) {
	v, ok := r.nodes[id]
	return v, ok
}

// ByKeyID returns the valid, unrevoked node whose identity key is keyID.
// This is receiver rule 4's question.
func (r *Roster) ByKeyID(keyID idkey.KeyID) (NodeView, bool) {
	id, ok := r.byKey[keyID]
	if !ok {
		return NodeView{}, false
	}
	return r.nodes[id], true
}

// Nodes returns every valid node, ordered by node id.
func (r *Roster) Nodes() []NodeView {
	out := make([]NodeView, 0, len(r.nodes))
	for _, v := range r.nodes {
		out = append(out, v)
	}
	slices.SortFunc(out, func(a, b NodeView) int { return compareStrings(a.Record.GetNodeId(), b.Record.GetNodeId()) })
	return out
}

// CurrentEpochKey returns the newest valid epoch key of a valid node.
func (r *Roster) CurrentEpochKey(nodeID string) (EpochKey, bool) {
	if _, ok := r.nodes[nodeID]; !ok {
		return EpochKey{}, false
	}
	k, ok := r.epochs[nodeID]
	return k, ok
}

// Hubs returns the scope record's hubs that are valid nodes, in its order.
func (r *Roster) Hubs() []NodeView {
	var out []NodeView
	for _, id := range r.scopeRecord.GetHubs() {
		if v, ok := r.nodes[id]; ok {
			out = append(out, v)
		}
	}
	return out
}

// HoldersAllowed returns the valid nodes allowed to hold role.
func (r *Roster) HoldersAllowed(role string) []NodeView {
	var out []NodeView
	for _, v := range r.Nodes() {
		if slices.Contains(v.Record.GetRolesAllowed(), role) {
			out = append(out, v)
		}
	}
	return out
}

// IsAdmin reports whether keyID is a valid, unrevoked admin key.
func (r *Roster) IsAdmin(keyID idkey.KeyID) bool {
	_, ok := r.admins[keyID]
	return ok
}

// IsRevoked reports whether keyID has a valid revocation.
func (r *Roster) IsRevoked(keyID idkey.KeyID) bool { return r.revoked[keyID] != nil }

// Revocations returns the valid revocation records, ordered by key id. Their
// node_id, nats_user and mailbox are what the signer says and are checked
// against nothing: show them, or refuse a new device that asks for the same
// NATS user or mailbox, but never drop a user or mail because of them
// (contracts 1.4).
func (r *Roster) Revocations() []*thalmeshv1.RevocationRecord {
	ids := make([]idkey.KeyID, 0, len(r.revoked))
	for id := range r.revoked {
		ids = append(ids, id)
	}
	slices.SortFunc(ids, func(a, b idkey.KeyID) int { return bytes.Compare(a[:], b[:]) })
	out := make([]*thalmeshv1.RevocationRecord, len(ids))
	for i, id := range ids {
		out[i] = r.revoked[id]
	}
	return out
}

// RevocationNames reports whether any valid revocation names the NATS user or
// the mailbox. A key can have several, and Revocations shows one of them.
func (r *Roster) RevocationNames(natsUser, mailbox string) bool {
	return r.named["u:"+natsUser] || r.named["m:"+mailbox]
}

func (r *Roster) addNamed(rv *thalmeshv1.RevocationRecord) {
	if u := rv.GetNatsUser(); u != "" {
		r.named["u:"+u] = true
	}
	if m := rv.GetMailbox(); m != "" {
		r.named["m:"+m] = true
	}
}

func compareStrings(a, b string) int {
	switch {
	case a < b:
		return -1
	case a > b:
		return 1
	}
	return 0
}

// IsKnownAdmin reports whether keyID has a valid root-signed admin record
// (A1, A2), revoked or not: what the root may name when it revokes an admin.
func (r *Roster) IsKnownAdmin(keyID idkey.KeyID) bool {
	_, ok := r.known[keyID]
	return ok
}

// InboxOfAdmin reports whether name is the key id hex of a root-signed
// admin, revoked or not: such a name is that admin's inbox (N4).
func (r *Roster) InboxOfAdmin(name string) bool {
	id, err := idkey.ParseKeyID(name)
	return err == nil && r.IsKnownAdmin(id)
}

// AdminNATSUsers returns the NATS users of the valid admins.
func (r *Roster) AdminNATSUsers() []string {
	var out []string
	for _, a := range r.admins {
		if u := a.record.GetNatsUser(); u != "" {
			out = append(out, u)
		}
	}
	slices.Sort(out)
	return out
}
